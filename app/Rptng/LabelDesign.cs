// ========================================================================
// FILE: Reporting/LabelDesign.cs
// PROJECT: SHOUTECH ERP — Barcode Designer store (services phase B4)
// Named label designs per company (migration 117, label_designs):
// label size, symbology (Code 128 / Code 39), module/bar sizes,
// fonts, colors, visible elements. The JSON payload is also the
// encrypted .lbl file content. The designer window's local file
// (barcode-design.cfg) remains the working fallback.
// ========================================================================

#nullable enable

using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.App.Common;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Reporting;

/// <summary>One barcode-label design (the BcdDesWin design surface,
/// persisted). Color fields carry the designer's palette names.</summary>
public sealed class LabelDesign
{
    public const int CurrentVersion = 4;

    public const string SymbologyCode128 = "CODE128";
    public const string SymbologyCode39 = "CODE39";
    public const string SymbologyEan13 = "EAN13";
    public const string SymbologyQr = "QR";

    public int Version { get; set; } = CurrentVersion;
    public string Name { get; set; } = string.Empty;

    /// <summary>CODE128 or CODE39.</summary>
    public string Symbology { get; set; } = SymbologyCode128;

    /// <summary>Legacy label width in WPF device-independent units.
    /// Kept in sync with WidthMm so older readers still open a
    /// design written by the millimetre-first designer.</summary>
    public double Width { get; set; } = 144;

    /// <summary>Legacy label height in WPF device-independent units.</summary>
    public double Height { get; set; } = 189;

    /// <summary>Roll-label width in millimetres. This is the
    /// user-facing size: roll paper is bought and loaded by its
    /// millimetre size (for example 25 x 38 or 38 x 50), never by
    /// screen pixels. Zero means an older payload that only carried
    /// the legacy size; Normalized() recovers it.</summary>
    public double WidthMm { get; set; }

    /// <summary>Roll-label height in millimetres.</summary>
    public double HeightMm { get; set; }
    /// <summary>Barcode narrow-module width in millimetres.</summary>
    public double ModuleWidth { get; set; } = 0.53;
    /// <summary>Barcode bar height in millimetres.</summary>
    public double BarHeight { get; set; } = 11.64;
    public string Font { get; set; } = "Segoe UI";
    public double FontSize { get; set; } = 13;
    public bool Bold { get; set; } = true;
    public string TextColor { get; set; } = "Black";
    public string BarColor { get; set; } = "Black";
    public string Background { get; set; } = "White";
    public bool ShowName { get; set; } = true;
    public bool ShowPrice { get; set; } = true;
    public bool ShowCode { get; set; } = true;
    // All item/company label data (owner 2026-12-16). Kept beside
    // the free-form Elements: the flags drive the starter layout
    // and the legacy stacked rendering of pre-element designs.
    public bool ShowCompanyName { get; set; }
    public bool ShowPhone { get; set; }
    public bool ShowAddress { get; set; }
    public bool ShowItemCode { get; set; }
    public bool ShowUnit { get; set; }
    public bool ShowWholesalePrice { get; set; }
    public bool ShowClass { get; set; }
    public bool ShowBrand { get; set; }
    public bool ShowExpiryDate { get; set; }
    public bool ShowProductionDate { get; set; }
    public bool ShowPrintDate { get; set; }
    public bool ShowHalfWholesalePrice { get; set; }
    public bool ShowPurchasePrice { get; set; }
    public bool ShowCostPrice { get; set; }
    public bool ShowSpecialPrice { get; set; }
    public bool ShowColor { get; set; }
    public bool ShowSize { get; set; }
    public bool ShowModel { get; set; }

    /// <summary>Adhesive-roll layout (unified print designer):
    /// labels across the roll, gap between labels, and whether
    /// the printer cuts after each label.</summary>
    public int RollColumns { get; set; } = 1;
    /// <summary>Stock layout: ROLL for continuous media, A4 for die-cut sheet stock.</summary>
    public string StockKind { get; set; } = "ROLL";
    public int SheetRows { get; set; } = 1;
    public double PitchXmm { get; set; }
    public double PitchYmm { get; set; }
    /// <summary>Displayed measurement unit. Stored geometry remains millimetres.</summary>
    public string BarcodeUnit { get; set; } = "MM";
    /// <summary>Quiet-zone width around linear barcode symbols, in millimetres.</summary>
    public double QuietZoneMm { get; set; } = 2;
    public double GapMm { get; set; }
    public double PageMarginLeftMm { get; set; } = 3;
    public double PageMarginTopMm { get; set; } = 3;
    public double PageMarginRightMm { get; set; } = 3;
    public double PageMarginBottomMm { get; set; } = 3;
    public bool CutAfterLabel { get; set; }

    /// <summary>Free-form label elements, positioned in millimetres from the label's top-left corner.</summary>
    public List<LabelDesignElement> Elements { get; set; } = new();

    /// <summary>Vertical guide positions (mm from left), created
    /// from the top ruler; elements snap to them while dragging.
    /// Design-time only, never printed.</summary>
    public List<double> GuidesXmm { get; set; } = new();
    /// <summary>Horizontal guide positions (mm from top).</summary>
    public List<double> GuidesYmm { get; set; } = new();

    /// <summary>Label variables offered by the designer, as
    /// (field key, localization caption key). CLASS (صنف) and
    /// ITEMS_GROUP are distinct entities and stay distinct here.</summary>
    public static IReadOnlyList<(string Key, string CaptionKey)> Variables { get; } = new[]
    {
        ("ITEM_NAME", "BarcodeDesign.Var.ItemName"),
        ("ITEM_CODE", "BarcodeDesign.Var.ItemCode"),
        ("BARCODE", "BarcodeDesign.Var.Barcode"),
        ("GS1_LINK", "BarcodeDesign.Var.Gs1Link"),
        ("SALE_PRICE", "BarcodeDesign.Var.SalePrice"),
        ("WHOLESALE_PRICE", "BarcodeDesign.Var.WholesalePrice"),
        ("HALF_WHOLESALE_PRICE", "BarcodeDesign.Var.HalfWholesalePrice"),
        ("PURCHASE_PRICE", "BarcodeDesign.Var.PurchasePrice"),
        ("COST_PRICE", "BarcodeDesign.Var.CostPrice"),
        ("SPECIAL_PRICE", "BarcodeDesign.Var.SpecialPrice"),
        ("COLOR", "BarcodeDesign.Var.Color"),
        ("SIZE", "BarcodeDesign.Var.Size"),
        ("MODEL", "BarcodeDesign.Var.Model"),
        ("DESCRIPTION", "BarcodeDesign.Var.Description"),
        ("UNIT", "BarcodeDesign.Var.Unit"),
        ("CLASS", "BarcodeDesign.Var.Class"),
        ("ITEMS_GROUP", "BarcodeDesign.Var.ItemsGroup"),
        ("BRAND", "BarcodeDesign.Var.Brand"),
        ("COMPANY_NAME", "BarcodeDesign.Var.CompanyName"),
        ("COMPANY_ADDRESS", "BarcodeDesign.Var.CompanyAddress"),
        ("COMPANY_PHONE", "BarcodeDesign.Var.CompanyPhone"),
        ("COMPANY_TAX_NUMBER", "BarcodeDesign.Var.CompanyTaxNumber"),
        ("COMPANY_EMAIL", "BarcodeDesign.Var.CompanyEmail"),
        ("COMPANY_WEBSITE", "BarcodeDesign.Var.CompanyWebsite"),
        ("CURRENCY", "BarcodeDesign.Var.Currency"),
        ("TAX_RATE", "BarcodeDesign.Var.TaxRate"),
        ("BRANCH", "BarcodeDesign.Var.Branch"),
        ("EXPIRY_DATE", "BarcodeDesign.Var.ExpiryDate"),
        ("PRODUCTION_DATE", "BarcodeDesign.Var.ProductionDate"),
        ("PRINT_DATE", "BarcodeDesign.Var.PrintDate")
    };

    /// <summary>Resolves one label variable against the printing
    /// window's values. PRINT_DATE falls back to today (Western
    /// digits, ISO order) when the caller supplies none.</summary>
    public static string ResolveVariable(
        string? key, IReadOnlyDictionary<string, string>? values)
    {
        var normalized = (key ?? string.Empty).Trim().ToUpperInvariant();
        if (normalized == "CATEGORY") normalized = "CLASS";
        if (values is not null)
        {
            if (values.TryGetValue(normalized, out var value))
                return value ?? string.Empty;
            foreach (var pair in values)
                if (string.Equals(pair.Key, normalized, StringComparison.OrdinalIgnoreCase))
                    return pair.Value ?? string.Empty;
        }
        return normalized == "PRINT_DATE"
            ? AppClock.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : string.Empty;
    }

    /// <summary>Builds the starter free-form layout (millimetres)
    /// from the Show* flags when a design has no elements yet, so
    /// a legacy design opens in the designer with every field it
    /// used to print, ready to drag. No-op when elements exist.</summary>
    public void EnsureStarterElements()
    {
        Elements ??= new List<LabelDesignElement>();
        if (Elements.Count > 0)
            return;
        Normalized();
        var width = Math.Max(12, WidthMm - 4);
        var y = 2d;
        void Field(string key, double height, double fontSize, bool bold = false)
        {
            Elements.Add(new LabelDesignElement
            {
                Kind = "FIELD", FieldKey = key, Xmm = 2, Ymm = y,
                WidthMm = width, HeightMm = height,
                Font = Font, FontSize = fontSize, Bold = bold,
                Color = TextColor
            });
            y += height + 1;
        }
        if (ShowCompanyName) Field("COMPANY_NAME", 5, 10, bold: true);
        if (ShowPhone) Field("COMPANY_PHONE", 4, 8);
        if (ShowAddress) Field("COMPANY_ADDRESS", 4, 8);
        if (ShowName) Field("ITEM_NAME", 6, 11, bold: true);
        var barHeight = Math.Min(18, Math.Max(8, HeightMm * 0.38));
        Elements.Add(new LabelDesignElement
        {
            Kind = "BARCODE", FieldKey = "BARCODE", Xmm = 2, Ymm = y,
            WidthMm = width, HeightMm = barHeight, Color = BarColor
        });
        y += barHeight + 1;
        if (ShowPrice) Field("SALE_PRICE", 5, 11, bold: true);
        if (ShowCode) Field("BARCODE", 4, 8);
        if (ShowItemCode) Field("ITEM_CODE", 4, 8);
        if (ShowUnit) Field("UNIT", 4, 8);
        if (ShowWholesalePrice) Field("WHOLESALE_PRICE", 4, 8);
        if (ShowClass) Field("CLASS", 4, 8);
        if (ShowBrand) Field("BRAND", 4, 8);
        if (ShowExpiryDate) Field("EXPIRY_DATE", 4, 8);
        if (ShowProductionDate) Field("PRODUCTION_DATE", 4, 8);
        if (ShowPrintDate) Field("PRINT_DATE", 4, 8);
        if (ShowHalfWholesalePrice) Field("HALF_WHOLESALE_PRICE", 4, 8);
        if (ShowPurchasePrice) Field("PURCHASE_PRICE", 4, 8);
        if (ShowCostPrice) Field("COST_PRICE", 4, 8);
        if (ShowSpecialPrice) Field("SPECIAL_PRICE", 4, 8);
        if (ShowColor) Field("COLOR", 4, 8);
        if (ShowSize) Field("SIZE", 4, 8);
        if (ShowModel) Field("MODEL", 4, 8);
        Normalized();
    }

    /// <summary>Common adhesive-roll label sizes in millimetres,
    /// offered first in the designer. Custom sizes remain editable
    /// in the width/height millimetre fields beside the preset.</summary>
    public static IReadOnlyList<(double WidthMm, double HeightMm)> RollPresets { get; } =
        new[]
        {
            (25d, 38d), (38d, 25d), (38d, 50d), (50d, 30d),
            (50d, 50d), (58d, 40d), (80d, 50d), (100d, 50d),
            (100d, 100d), (50.8d, 25.4d), (50.8d, 76.2d), (76.2d, 50.8d),
            (101.6d, 101.6d), (101.6d, 152.4d)
        };

    /// <summary>Normalizes the millimetre size and keeps the legacy
    /// device-independent size in sync. Designs saved before the
    /// millimetre fields existed carry only Width/Height, so their
    /// physical size is recovered from those values instead of
    /// silently resizing the label.</summary>
    public LabelDesign Normalized()
    {
        if (!double.IsFinite(WidthMm) || WidthMm <= 0)
            WidthMm = PageSetup.DipToMm(Width);
        if (!double.IsFinite(HeightMm) || HeightMm <= 0)
            HeightMm = PageSetup.DipToMm(Height);
        WidthMm = Math.Clamp(WidthMm, 10, 200);
        HeightMm = Math.Clamp(HeightMm, 10, 300);
        Width = PageSetup.MmToDip(WidthMm);
        Height = PageSetup.MmToDip(HeightMm);
        ModuleWidth = double.IsFinite(ModuleWidth) ? Math.Clamp(ModuleWidth, 0.1, 3) : 0.53;
        BarHeight = double.IsFinite(BarHeight) ? Math.Clamp(BarHeight, 1, 100) : 11.64;
        RollColumns = Math.Clamp(RollColumns, 1, 12);
        SheetRows = Math.Clamp(SheetRows, 1, 30);
        StockKind = string.Equals(StockKind, "A4", StringComparison.OrdinalIgnoreCase) ? "A4" : "ROLL";
        BarcodeUnit = BarcodeUnit?.ToUpperInvariant() switch { "IN" => "IN", "MIL" => "MIL", _ => "MM" };
        QuietZoneMm = double.IsFinite(QuietZoneMm) ? Math.Clamp(QuietZoneMm, 0, 20) : 2;
        GapMm = double.IsFinite(GapMm) ? Math.Clamp(GapMm, 0, 50) : 0;
        PitchXmm = double.IsFinite(PitchXmm) && PitchXmm >= WidthMm ? Math.Clamp(PitchXmm, WidthMm, 250) : WidthMm + GapMm;
        PitchYmm = double.IsFinite(PitchYmm) && PitchYmm >= HeightMm ? Math.Clamp(PitchYmm, HeightMm, 300) : HeightMm + GapMm;
        PageMarginLeftMm = double.IsFinite(PageMarginLeftMm) ? Math.Clamp(PageMarginLeftMm, 0, 50) : 3;
        PageMarginTopMm = double.IsFinite(PageMarginTopMm) ? Math.Clamp(PageMarginTopMm, 0, 50) : 3;
        PageMarginRightMm = double.IsFinite(PageMarginRightMm) ? Math.Clamp(PageMarginRightMm, 0, 50) : 3;
        PageMarginBottomMm = double.IsFinite(PageMarginBottomMm) ? Math.Clamp(PageMarginBottomMm, 0, 50) : 3;
        Elements ??= new List<LabelDesignElement>();
        Elements.RemoveAll(e => e is null);
        GuidesXmm = CleanGuides(GuidesXmm, WidthMm);
        GuidesYmm = CleanGuides(GuidesYmm, HeightMm);
        foreach (var element in Elements)
        {
            element.Normalize();
            element.WidthMm = Math.Min(element.WidthMm, Math.Max(1, WidthMm - element.Xmm));
            element.HeightMm = Math.Min(element.HeightMm, Math.Max(1, HeightMm - element.Ymm));
            element.Xmm = Math.Clamp(element.Xmm, 0, Math.Max(0, WidthMm - element.WidthMm));
            element.Ymm = Math.Clamp(element.Ymm, 0, Math.Max(0, HeightMm - element.HeightMm));
        }
        return this;
    }

    private static List<double> CleanGuides(List<double>? guides, double extent)
        => (guides ?? new List<double>())
            .Where(g => double.IsFinite(g) && g >= 0 && g <= extent)
            .Select(g => Math.Round(g, 2)).Distinct().OrderBy(g => g).ToList();

    /// <summary>Groups the named elements so they select and move
    /// as one object (FastReport/ZebraDesigner group semantics).
    /// Returns the new group id, or empty when fewer than two
    /// elements match.</summary>
    public string GroupElements(IEnumerable<string> elementIds)
    {
        var ids = new HashSet<string>(elementIds ?? Enumerable.Empty<string>());
        var members = Elements.Where(e => ids.Contains(e.Id)).ToList();
        if (members.Count < 2) return string.Empty;
        var groupId = Guid.NewGuid().ToString("N");
        foreach (var member in members) member.GroupId = groupId;
        return groupId;
    }

    /// <summary>Clears grouping from the named elements; returns
    /// how many were ungrouped.</summary>
    public int UngroupElements(IEnumerable<string> elementIds)
    {
        var ids = new HashSet<string>(elementIds ?? Enumerable.Empty<string>());
        var count = 0;
        foreach (var element in Elements.Where(e => ids.Contains(e.Id) && e.GroupId.Length > 0))
        {
            element.GroupId = string.Empty;
            count++;
        }
        return count;
    }

    /// <summary>Find/replace inside the design: matches fixed text
    /// and bound field keys (case-insensitive). Field keys are
    /// rewritten upper-case so bindings stay canonical. Returns
    /// the number of elements changed.</summary>
    public int ReplaceInElements(string find, string replace)
    {
        if (string.IsNullOrEmpty(find)) return 0;
        var changed = 0;
        foreach (var element in Elements)
        {
            var touched = false;
            if (element.Kind == "TEXT" && element.Text.Contains(find, StringComparison.OrdinalIgnoreCase))
            {
                element.Text = element.Text.Replace(find, replace ?? string.Empty, StringComparison.OrdinalIgnoreCase);
                touched = true;
            }
            if (element.FieldKey.Contains(find, StringComparison.OrdinalIgnoreCase))
            {
                element.FieldKey = element.FieldKey
                    .Replace(find, replace ?? string.Empty, StringComparison.OrdinalIgnoreCase)
                    .Trim().ToUpperInvariant();
                touched = true;
            }
            if (touched) changed++;
        }
        return changed;
    }

    /// <summary>Template repair: brings a damaged or hand-edited
    /// design back to a printable state without inventing data —
    /// drops null/unbound/broken-image elements, removes exact
    /// duplicates, re-ids duplicate element ids, clears orphan
    /// one-member groups, drops out-of-range guides, and clamps
    /// every element inside the label. Returns one code per fix
    /// applied so the designer can report what changed.</summary>
    public IReadOnlyList<string> Repair()
    {
        var fixes = new List<string>();
        Elements ??= new List<LabelDesignElement>();
        if (Elements.RemoveAll(e => e is null) > 0) fixes.Add("null-element");
        foreach (var element in Elements) element.Normalize();
        if (Elements.RemoveAll(e => e.Kind == "FIELD" && e.FieldKey.Length == 0) > 0)
            fixes.Add("unbound-field");
        foreach (var element in Elements.Where(e => e.Kind == "BARCODE" && e.FieldKey.Length == 0))
        {
            element.FieldKey = "BARCODE";
            fixes.Add("barcode-key");
        }
        if (Elements.RemoveAll(e => e.Kind == "IMAGE"
                && !e.Text.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) > 0)
            fixes.Add("broken-image");
        var seen = new HashSet<string>();
        if (Elements.RemoveAll(e => !seen.Add(
                $"{e.Kind}|{e.FieldKey}|{e.Text}|{e.Xmm:0.##}|{e.Ymm:0.##}|{e.WidthMm:0.##}|{e.HeightMm:0.##}")) > 0)
            fixes.Add("duplicate-element");
        var ids = new HashSet<string>();
        foreach (var element in Elements.Where(e => !ids.Add(e.Id)))
        {
            element.Id = Guid.NewGuid().ToString("N");
            fixes.Add("duplicate-id");
        }
        foreach (var orphan in Elements
                     .Where(e => e.GroupId.Length > 0)
                     .GroupBy(e => e.GroupId).Where(g => g.Count() < 2)
                     .SelectMany(g => g))
        {
            orphan.GroupId = string.Empty;
            fixes.Add("orphan-group");
        }
        var guidesBefore = (GuidesXmm?.Count ?? 0) + (GuidesYmm?.Count ?? 0);
        Normalized();
        if (((GuidesXmm?.Count ?? 0) + (GuidesYmm?.Count ?? 0)) != guidesBefore)
            fixes.Add("guide-out-of-range");
        return fixes;
    }

    /// <summary>Projects the design onto the sheet printer's style.</summary>
    public LabelStyle ToStyle()
    {
        Normalized();
        return new()
        {
        Symbology = Symbology,
        WidthMm = WidthMm,
        HeightMm = HeightMm,
        ModuleWidth = ModuleWidth,
        BarHeight = BarHeight,
        BarColorName = BarColor,
        BackgroundName = Background,
        TextColorName = TextColor,
        FontSize = FontSize,
        Bold = Bold,
        ShowName = ShowName,
        ShowPrice = ShowPrice,
        ShowCode = ShowCode,
        ShowCompanyName = ShowCompanyName,
        ShowPhone = ShowPhone,
        ShowAddress = ShowAddress,
        ShowItemCode = ShowItemCode,
        ShowUnit = ShowUnit,
        ShowWholesalePrice = ShowWholesalePrice,
        ShowClass = ShowClass,
        ShowBrand = ShowBrand,
        ShowExpiryDate = ShowExpiryDate,
        ShowProductionDate = ShowProductionDate,
        ShowPrintDate = ShowPrintDate,
        Elements = Elements.ToList(),
        QuietZoneMm = QuietZoneMm
        };
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    /// <summary>Designer find: index of the next element (wrapping,
    /// starting after <paramref name="startAfterIndex"/>) whose text
    /// or field key contains the query, case-insensitive; -1 when
    /// nothing matches. Field cubes match by key so a designer can
    /// locate e.g. every PRICE cube.</summary>
    public static int FindNextElementIndex(
        IReadOnlyList<LabelDesignElement> elements, int startAfterIndex, string? query)
    {
        var needle = (query ?? string.Empty).Trim();
        if (elements.Count == 0 || needle.Length == 0) return -1;
        for (var step = 1; step <= elements.Count; step++)
        {
            var i = ((startAfterIndex + step) % elements.Count + elements.Count) % elements.Count;
            var e = elements[i];
            // Text search hits literal TEXT elements only (an image
            // payload containing the needle is not a text match);
            // field cubes match by their bound key.
            if ((string.Equals(e.Kind, "TEXT", StringComparison.OrdinalIgnoreCase)
                    && (e.Text?.Contains(needle, StringComparison.OrdinalIgnoreCase) ?? false))
                || (string.Equals(e.Kind, "FIELD", StringComparison.OrdinalIgnoreCase)
                    && (e.FieldKey?.Contains(needle, StringComparison.OrdinalIgnoreCase) ?? false)))
                return i;
        }
        return -1;
    }

    /// <summary>Designer replace-all: rewrites literal text inside
    /// TEXT elements only — field keys and image payloads are never
    /// touched, so a replace can never break a bound cube. Returns
    /// the number of elements changed.</summary>
    public static int ReplaceAllText(
        IReadOnlyList<LabelDesignElement> elements, string? find, string? replace)
    {
        var needle = find ?? string.Empty;
        if (needle.Length == 0) return 0;
        var changed = 0;
        foreach (var e in elements)
        {
            if (!string.Equals(e.Kind, "TEXT", StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrEmpty(e.Text)
                || !e.Text.Contains(needle, StringComparison.OrdinalIgnoreCase))
                continue;
            e.Text = ReplaceIgnoreCase(e.Text, needle, replace ?? string.Empty);
            changed++;
        }
        return changed;
    }

    private static string ReplaceIgnoreCase(string text, string find, string replace)
    {
        var result = new System.Text.StringBuilder();
        var at = 0;
        while (true)
        {
            var hit = text.IndexOf(find, at, StringComparison.OrdinalIgnoreCase);
            if (hit < 0) { result.Append(text, at, text.Length - at); break; }
            result.Append(text, at, hit - at).Append(replace);
            at = hit + find.Length;
        }
        return result.ToString();
    }

    public string ToJson() => JsonSerializer.Serialize(Normalized(), JsonOptions);

    /// <summary>Parses a design payload; null when unsupported
    /// (callers surface DSG-8103).</summary>
    public static LabelDesign? FromJson(string payloadJson)
    {
        LabelDesign? design;
        try
        {
            design = JsonSerializer.Deserialize<LabelDesign>(payloadJson, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }

        if (design is null || design.Version is < 1 or > CurrentVersion)
            return null;
        // Versions 1-2 stored barcode dimensions in WPF device-independent
        // units. Convert them once to physical millimetres while preserving
        // the existing printed size.
        if (design.Version <= 2)
        {
            design.ModuleWidth = PageSetup.DipToMm(design.ModuleWidth);
            design.BarHeight = PageSetup.DipToMm(design.BarHeight);
        }
        design.Version = CurrentVersion;
        design.Elements ??= new List<LabelDesignElement>();
        design.Elements.RemoveAll(e => e is null);
        foreach (var element in design.Elements)
            element.Normalize();
        design.Symbology = string.Equals(design.Symbology, SymbologyCode39, StringComparison.OrdinalIgnoreCase)
            ? SymbologyCode39
            : string.Equals(design.Symbology, SymbologyEan13, StringComparison.OrdinalIgnoreCase)
                ? SymbologyEan13
                : string.Equals(design.Symbology, SymbologyQr, StringComparison.OrdinalIgnoreCase)
                    ? SymbologyQr
                    : SymbologyCode128;
        design.Normalized();
        design.RollColumns = Math.Clamp(design.RollColumns, 1, 12);
        design.GapMm = double.IsFinite(design.GapMm) ? Math.Clamp(design.GapMm, 0, 50) : 0;
        return design;
    }
}


/// <summary>One movable object on a barcode label design surface.</summary>
public sealed class LabelDesignElement
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Kind { get; set; } = "FIELD";
    public string FieldKey { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public double Xmm { get; set; }
    public double Ymm { get; set; }
    public double WidthMm { get; set; } = 20;
    public double HeightMm { get; set; } = 6;
    public string Font { get; set; } = "Segoe UI";
    public double FontSize { get; set; } = 10;
    public bool Bold { get; set; }
    public string Color { get; set; } = "Black";
    public string Alignment { get; set; } = "Center";
    public bool Visible { get; set; } = true;
    /// <summary>Group identity: elements sharing a non-empty
    /// GroupId select and move as one object. Empty = ungrouped.</summary>
    public string GroupId { get; set; } = string.Empty;

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        GroupId = (GroupId ?? string.Empty).Trim();
        // The class entity is "class", never "category" (owner naming rule); designs
        // saved with the old key keep printing their class value.
        FieldKey = (FieldKey ?? string.Empty).Trim().ToUpperInvariant();
        if (FieldKey == "CATEGORY") FieldKey = "CLASS";
        Kind = Kind?.Trim().ToUpperInvariant() switch
        {
            "TEXT" => "TEXT",
            "BARCODE" => "BARCODE",
            "IMAGE" => "IMAGE",
            "LINE" => "LINE",
            "RECTANGLE" => "RECTANGLE",
            _ => "FIELD"
        };
        Xmm = double.IsFinite(Xmm) ? Math.Clamp(Xmm, 0, 200) : 0;
        Ymm = double.IsFinite(Ymm) ? Math.Clamp(Ymm, 0, 300) : 0;
        WidthMm = double.IsFinite(WidthMm) ? Math.Clamp(WidthMm, 1, 200) : 20;
        HeightMm = double.IsFinite(HeightMm) ? Math.Clamp(HeightMm, 1, 300) : 6;
        FontSize = double.IsFinite(FontSize) ? Math.Clamp(FontSize, 5, 72) : 10;
        Font = string.IsNullOrWhiteSpace(Font) ? "Segoe UI" : Font;
        Color = string.IsNullOrWhiteSpace(Color) ? "Black" : Color;
        Alignment = Alignment?.Trim() switch
        {
            "Left" => "Left",
            "Right" => "Right",
            _ => "Center"
        };
    }
}


/// <summary>
/// Common commercial label-stock formats. Label dimensions are market stock formats,
/// not a single ISO-mandated label-size catalogue; the A4 sheet itself follows ISO 216.
/// </summary>
public sealed record LabelStockPreset(
    string Key, string DisplayName, string StockKind,
    double WidthMm, double HeightMm, int Columns, int Rows,
    double PitchXmm, double PitchYmm,
    double MarginLeftMm, double MarginTopMm);

public static class LabelStockCatalog
{
    public static IReadOnlyList<LabelStockPreset> All { get; } = new[]
    {
        new LabelStockPreset("ROLL_25X38", "Roll · 25 × 38 mm", "ROLL", 25, 38, 1, 1, 25, 38, 0, 0),
        new LabelStockPreset("ROLL_38X25", "Roll · 38 × 25 mm", "ROLL", 38, 25, 1, 1, 38, 25, 0, 0),
        new LabelStockPreset("ROLL_38X50", "Roll · 38 × 50 mm", "ROLL", 38, 50, 1, 1, 38, 50, 0, 0),
        new LabelStockPreset("ROLL_50X30", "Roll · 50 × 30 mm", "ROLL", 50, 30, 1, 1, 50, 30, 0, 0),
        new LabelStockPreset("ROLL_50X50", "Roll · 50 × 50 mm", "ROLL", 50, 50, 1, 1, 50, 50, 0, 0),
        new LabelStockPreset("ROLL_58X40", "Roll · 58 × 40 mm", "ROLL", 58, 40, 1, 1, 58, 40, 0, 0),
        new LabelStockPreset("ROLL_80X50", "Roll · 80 × 50 mm", "ROLL", 80, 50, 1, 1, 80, 50, 0, 0),
        new LabelStockPreset("ROLL_100X50", "Roll · 100 × 50 mm", "ROLL", 100, 50, 1, 1, 100, 50, 0, 0),
        new LabelStockPreset("ROLL_100X150", "Shipping · 100 × 150 mm", "ROLL", 100, 150, 1, 1, 100, 150, 0, 0),
        new LabelStockPreset("ROLL_2X1_IN", "Roll · 2 × 1 in · 50.8 × 25.4 mm", "ROLL", 50.8, 25.4, 1, 1, 50.8, 25.4, 0, 0),
        new LabelStockPreset("ROLL_2X3_IN", "Roll · 2 × 3 in · 50.8 × 76.2 mm", "ROLL", 50.8, 76.2, 1, 1, 50.8, 76.2, 0, 0),
        new LabelStockPreset("ROLL_3X2_IN", "Roll · 3 × 2 in · 76.2 × 50.8 mm", "ROLL", 76.2, 50.8, 1, 1, 76.2, 50.8, 0, 0),
        new LabelStockPreset("ROLL_4X4_IN", "Roll · 4 × 4 in · 101.6 × 101.6 mm", "ROLL", 101.6, 101.6, 1, 1, 101.6, 101.6, 0, 0),
        new LabelStockPreset("ROLL_4X6_IN", "Shipping · 4 × 6 in · 101.6 × 152.4 mm", "ROLL", 101.6, 152.4, 1, 1, 101.6, 152.4, 0, 0),
        new LabelStockPreset("A4_3X8_635X339", "A4 sheet · 3 × 8 · 63.5 × 33.9 mm", "A4", 63.5, 33.9, 3, 8, 66, 35, 6, 8.5),
        new LabelStockPreset("A4_2X7_991X381", "A4 sheet · 2 × 7 · 99.1 × 38.1 mm", "A4", 99.1, 38.1, 2, 7, 102, 40, 3, 8.5),
        new LabelStockPreset("A4_4X11_485X254", "A4 sheet · 4 × 11 · 48.5 × 25.4 mm", "A4", 48.5, 25.4, 4, 11, 51, 26, 3, 5.5)
    };
}

/// <summary>Barcode dimensions are entered in the selected unit and normalized to millimetres.</summary>
public static class BarcodeMeasurement
{
    public static double ToMillimetres(double value, string? unit) => unit?.ToUpperInvariant() switch
    {
        "IN" => value * 25.4,
        "MIL" => value * 0.0254,
        _ => value
    };

    public static double FromMillimetres(double value, string? unit) => unit?.ToUpperInvariant() switch
    {
        "IN" => value / 25.4,
        "MIL" => value / 0.0254,
        _ => value
    };

    public static string Format(double millimetres, string? unit)
        => FromMillimetres(millimetres, unit).ToString("0.####", CultureInfo.InvariantCulture);
}

/// <summary>One row of the label_designs list (designer window).</summary>
public sealed record LabelDesignListItem(int DesignID, string DesignName, bool IsDefault);

/// <summary>Persistence for label_designs (migration 117),
/// mirroring DocDesignRepo's provider handling.</summary>
public static class LabelDesignRepo
{
    private static bool IsPg => DatabaseRuntime.IsPostgreSql();

    private static DbConnection Open()
    {
        var cs = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("Database connection is not configured.");
        return IsPg
            ? new ShouTech.Infrastructure.GuardedPgConnection(cs)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(cs));
    }

    private static string Now => IsPg ? "NOW()" : "CURRENT_TIMESTAMP";

    // DB-1005: SQLite returns Int64 for INTEGER columns while
    // PostgreSQL returns Int32, so Dapper cannot construct the
    // (int, string, bool) list record directly on SQLite. Map
    // through a settable long row, then convert.
    private sealed class ListRow
    {
        public long DesignID { get; set; }
        public string DesignName { get; set; } = "";
        public long IsDefault { get; set; }
    }

    public static async Task<IReadOnlyList<LabelDesignListItem>> ListAsync(
        Guid companyId, CancellationToken ct = default)
    {
        await using var db = Open();
        await db.OpenAsync(ct);
        var rows = await db.QueryAsync<ListRow>(new CommandDefinition("""
            SELECT DesignID, DesignName, IsDefault
            FROM label_designs
            WHERE IsDeleted = 0 AND CompanyID = @companyId
            ORDER BY IsDefault DESC, DesignName
            """, new { companyId = companyId.ToString("D") }, cancellationToken: ct));
        return rows
            .Select(r => new LabelDesignListItem(
                checked((int)r.DesignID), r.DesignName, r.IsDefault != 0))
            .ToList();
    }

    public static async Task<string?> LoadPayloadAsync(int designId, CancellationToken ct = default)
    {
        await using var db = Open();
        await db.OpenAsync(ct);
        var stored = await db.ExecuteScalarAsync<string?>(new CommandDefinition("""
            SELECT PayloadJson FROM label_designs
            WHERE IsDeleted = 0 AND DesignID = @designId
            """, new { designId }, cancellationToken: ct));
        return DesignFileSvc.UnprotectPayload(stored, PrnTgts.BarcodeLabel.Key);
    }

    /// <summary>The company's default label design, or null (the
    /// local working design / historic layout applies).</summary>
    public static async Task<LabelDesign?> LoadDefaultAsync(Guid companyId, CancellationToken ct = default)
    {
        await using var db = Open();
        await db.OpenAsync(ct);
        var payload = await db.ExecuteScalarAsync<string?>(new CommandDefinition("""
            SELECT PayloadJson FROM label_designs
            WHERE IsDeleted = 0 AND CompanyID = @companyId AND IsDefault = 1
            ORDER BY DesignID DESC
            """, new { companyId = companyId.ToString("D") }, cancellationToken: ct));
        var plain = DesignFileSvc.UnprotectPayload(payload, PrnTgts.BarcodeLabel.Key);
        return plain is null ? null : LabelDesign.FromJson(plain);
    }

    public static async Task<int> SaveAsync(
        Guid companyId, LabelDesign design, bool makeDefault,
        int? existingId, int userId, CancellationToken ct = default)
    {
        await using var db = Open();
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var user = userId.ToString(CultureInfo.InvariantCulture);
        var company = companyId.ToString("D");
        // Encrypted at rest, bound to the barcode-label type;
        // legacy plain payloads still read (any-version rule).
        var payload = DesignFileSvc.ProtectPayload(
            design.ToJson(), PrnTgts.BarcodeLabel.Key);
        int id;

        if (existingId is int updateId)
        {
            var updated = await db.ExecuteAsync(new CommandDefinition($"""
                UPDATE label_designs
                SET DesignName = @name, PayloadJson = @payload,
                    UpdatedBy = @user, UpdatedAt = {Now}
                WHERE DesignID = @updateId AND CompanyID = @company AND IsDeleted = 0
                """, new { name = design.Name, payload, user, updateId, company }, tx, cancellationToken: ct));
            if (updated == 0)
                throw new InvalidOperationException("The design no longer exists.");
            id = updateId;
        }
        else
        {
            id = await db.ExecuteScalarAsync<int>(new CommandDefinition($"""
                INSERT INTO label_designs (CompanyID, DesignName, IsDefault, PayloadJson, CreatedBy)
                VALUES (@company, @name, 0, @payload, @user)
                {(IsPg ? "RETURNING DesignID" : "; SELECT last_insert_rowid()")}
                """, new { company, name = design.Name, payload, user }, tx, cancellationToken: ct));
        }

        if (makeDefault)
        {
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE label_designs SET IsDefault = 0
                WHERE CompanyID = @company AND IsDeleted = 0
                """, new { company }, tx, cancellationToken: ct));
            await db.ExecuteAsync(new CommandDefinition($"""
                UPDATE label_designs SET IsDefault = 1, UpdatedBy = @user, UpdatedAt = {Now}
                WHERE DesignID = @id
                """, new { user, id }, tx, cancellationToken: ct));
        }

        await tx.CommitAsync(ct);
        return id;
    }

    public static async Task SetDefaultAsync(
        int designId, Guid companyId, int userId, CancellationToken ct = default)
    {
        await using var db = Open();
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var company = companyId.ToString("D");
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE label_designs SET IsDefault = 0
            WHERE CompanyID = @company AND IsDeleted = 0
            """, new { company }, tx, cancellationToken: ct));
        var updated = await db.ExecuteAsync(new CommandDefinition($"""
            UPDATE label_designs SET IsDefault = 1, UpdatedBy = @user, UpdatedAt = {Now}
            WHERE DesignID = @designId AND CompanyID = @company AND IsDeleted = 0
            """, new { user = userId.ToString(CultureInfo.InvariantCulture), designId, company },
            tx, cancellationToken: ct));
        if (updated == 0)
            throw new InvalidOperationException("The design no longer exists.");
        await tx.CommitAsync(ct);
    }

    public static async Task DeleteAsync(int designId, int userId, CancellationToken ct = default)
    {
        await using var db = Open();
        await db.OpenAsync(ct);
        await db.ExecuteAsync(new CommandDefinition($"""
            UPDATE label_designs
            SET IsDeleted = 1, IsDefault = 0, DeletedAt = {Now},
                DeletedBy = @user, UpdatedBy = @user, UpdatedAt = {Now}
            WHERE DesignID = @designId AND IsDeleted = 0
            """, new { user = userId.ToString(CultureInfo.InvariantCulture), designId },
            cancellationToken: ct));
    }

    /// <summary>
    /// Print-path resolver for the label sheets (BcdGenWin): the
    /// current company's default label design. Failures are reported
    /// centrally and degrade to null (historic layout) — printing
    /// never breaks because a design could not be loaded.
    /// </summary>
    /// <summary>Ready barcode label designs shipped with the
    /// program (owner 2026-12-18): English names encoding window +
    /// roll size, materialized as encrypted .lbl files under
    /// Settings/Designs/BARCODE_LABEL and listed in
    /// the Print dropdown and designer combo beside saved designs.
    /// Negative ids distinguish them from database designs; opening
    /// one in the designer edits a copy, Save stores it as the
    /// user's own design.</summary>
    public static IReadOnlyList<LabelDesign> ReadyDesigns { get; } = new[]
    {
        Ready("barcode25x38", 25, 38),
        Ready("barcode38x25", 38, 25),
        Ready("barcode38x50", 38, 50),
        Ready("barcode50x30", 50, 30),
        Ready("barcode58x40", 58, 40),
        Ready("barcode80x50", 80, 50),
        Ready("barcode100x50", 100, 50),
        Ready("barcode100x150", 100, 150)
    };

    private static LabelDesign Ready(string name, double widthMm, double heightMm)
    {
        var design = new LabelDesign
        {
            Name = name,
            WidthMm = widthMm,
            HeightMm = heightMm,
            RollColumns = 1,
            ShowCompanyName = heightMm >= 40,
            ShowPhone = heightMm >= 50,
            ShowName = true,
            ShowPrice = true,
            ShowCode = true
        };
        design.EnsureStarterElements();
        return design.Normalized();
    }

    /// <summary>Designs folder scheme (owner 2026-12-18):
    /// %LocalAppData%\ShouTech\ERP\Settings\Designs\&lt;TARGET_KEY&gt;\,
    /// barcode designs under BARCODE_LABEL with .lbl files.</summary>
    public static string ReadyDesignFolder => AppPaths.Settings;

    /// <summary>Writes any missing ready designs as encrypted
    /// per-type files (.lbl). Existing files are never
    /// overwritten, so a user's edited copy survives.</summary>
    public static void EnsureReadyDesignFiles(string? folder = null)
    {
        try
        {
            // Ready designs live in the opaque design container
            // (owner 2026-12-30), never visible per-window folders.
            var existing = DesignFolderSvc.ListDesigns(
                PrnTgts.BarcodeLabel, folder).Select(c => c.Name).ToHashSet(
                StringComparer.OrdinalIgnoreCase);
            foreach (var design in ReadyDesigns)
                if (!existing.Contains(design.Name))
                    DesignFolderSvc.SaveDesign(PrnTgts.BarcodeLabel,
                        design.Name, design.ToJson(), folder);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DesignFileInvalid, ex,
                "LabelDesignRepo.EnsureReadyDesignFiles");
        }
    }

    /// <summary>Ready entries: the shipped catalog plus any other
    /// encrypted .lbl design already seeded in the designs folder
    /// (for example barcodeLabelRoll), by English file name.</summary>
    public static IReadOnlyList<string> ReadyEntryNames()
    {
        EnsureReadyDesignFiles();
        var names = ReadyDesigns.Select(d => d.Name).ToList();
        try
        {
            foreach (var choice in DesignFolderSvc.ListDesigns(
                         PrnTgts.BarcodeLabel)
                         .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
                if (!names.Contains(choice.Name, StringComparer.OrdinalIgnoreCase))
                    names.Add(choice.Name);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DesignFileInvalid, ex,
                "LabelDesignRepo.ReadyEntryNames");
        }
        return names;
    }

    /// <summary>Saved barcode designs of the current company,
    /// for the Print-button design dropdown and the designer
    /// combo (same list, default marked by the caller).</summary>
    public static async Task<IReadOnlyList<LabelDesignListItem>> ListCurrentAsync(
        string companyCode)
    {
        try
        {
            var companies = await CoLocalStore.LoadAsync();
            var rec = companies.FirstOrDefault(c =>
                string.Equals(c.Code, companyCode, StringComparison.OrdinalIgnoreCase));
            var saved = rec is null
                ? Array.Empty<LabelDesignListItem>()
                : await ListAsync(rec.CompanyId);
            var ready = ReadyEntryNames()
                .Select((name, i) => new LabelDesignListItem(-(i + 1), name, false))
                .Where(r => saved.All(sv => !string.Equals(
                    sv.DesignName, r.DesignName, StringComparison.OrdinalIgnoreCase)));
            return saved.Concat(ready).ToList();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DatabaseQueryFailed, ex,
                "LabelDesignRepo.ListCurrentAsync");
            return ReadyEntryNames()
                .Select((name, i) => new LabelDesignListItem(-(i + 1), name, false))
                .ToList();
        }
    }

    /// <summary>One saved design by id (Print dropdown choice),
    /// decrypted from its at-rest payload.</summary>
    public static async Task<LabelDesign?> LoadDesignAsync(int designId)
    {
        if (designId < 0)
        {
            var names = ReadyEntryNames();
            var index = -designId - 1;
            if (index >= names.Count)
                return null;
            var path = Path.Combine(ReadyDesignFolder,
                names[index] + PrnTgts.BarcodeLabel.Extension);
            if (File.Exists(path))
            {
                var payload = DesignFileSvc.ImportForTarget(
                    path, PrnTgts.BarcodeLabel, out _);
                if (payload is not null)
                    return LabelDesign.FromJson(payload);
            }
            var catalog = ReadyDesigns.FirstOrDefault(d => string.Equals(
                d.Name, names[index], StringComparison.OrdinalIgnoreCase));
            return catalog is null ? null : LabelDesign.FromJson(catalog.ToJson());
        }
        var stored = await LoadPayloadAsync(designId);
        return stored is null ? null : LabelDesign.FromJson(stored);
    }

    public static async Task<LabelDesign?> ResolveDefaultAsync(string companyCode)
    {
        try
        {
            var companies = await CoLocalStore.LoadAsync();
            var rec = companies.FirstOrDefault(c =>
                string.Equals(c.Code, companyCode, StringComparison.OrdinalIgnoreCase));
            return rec is null ? null : await LoadDefaultAsync(rec.CompanyId);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DatabaseQueryFailed, ex, "LabelDesignRepo.ResolveDefaultAsync");
            return null;
        }
    }
}
