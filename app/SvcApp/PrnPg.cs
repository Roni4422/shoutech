#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Windows;
using ShouTech.App.Reporting;

namespace ShouTech.App.Services;

/// <summary>
/// Unified print page setup + design targets (unified print
/// designer). One page-setup contract drives invoice, voucher/form,
/// report and label printing: sheet papers (A4/A5/A3/Letter/Legal/
/// custom), thermal rolls and adhesive label rolls. Each printable
/// window/document kind is a <see cref="PrnTgt"/> with its OWN
/// proprietary design-file extension; DesignFileSvc embeds the
/// target key in the encrypted envelope and refuses another
/// window's file on import.
/// </summary>
public sealed class PageSetup
{
    private static readonly string[] PrintConditions =
        { "Always", "SaleOnly", "ReturnOnly", "PaidInFull", "HasDiscount", "HasChange", "CreditOnly" };
    private static readonly string[] Directions = { "Auto", "LTR", "RTL" };
    private static readonly string[] PageTypes = { "Sheet", "Roll", "Label", "Custom" };
    internal static readonly string[] ReceiptElementKinds =
        { "AutoText", "Text", "Line", "Items", "Summary", "Payments" };

    public const string PaperA4 = "A4";
    public const string PaperA5 = "A5";
    public const string PaperA3 = "A3";
    public const string PaperLetter = "LETTER";
    public const string PaperLegal = "LEGAL";
    public const string PaperThermal58 = "THERMAL58";
    public const string PaperThermal80 = "THERMAL80";
    /// <summary>Receipt roll 7.20 x 28 cm (portrait; landscape swaps).</summary>
    public const string PaperRoll72 = "ROLL72X280";
    /// <summary>Receipt roll 4.80 x 21 cm (portrait; landscape swaps).</summary>
    public const string PaperRoll48 = "ROLL48X210";
    public const string PaperLabelRoll = "LABELROLL";
    public const string PaperCustom = "CUSTOM";

    public string PaperKey { get; set; } = PaperA4;
    public double WidthMm { get; set; } = 210;
    public double HeightMm { get; set; } = 297;
    public bool Landscape { get; set; }
    public double MarginTopMm { get; set; } = 10;
    public double MarginBottomMm { get; set; } = 10;
    public double MarginLeftMm { get; set; } = 10;
    public double MarginRightMm { get; set; } = 10;
    public double ScalePercent { get; set; } = 100;
    public int Copies { get; set; } = 1;
    /// <summary>Printer chosen for this design; empty = program
    /// default printer. Applied to the print dialog ticket/queue
    /// when the named queue is installed.</summary>
    public string PrinterName { get; set; } = string.Empty;
    public bool Collate { get; set; } = true;
    /// <summary>Send each copy as its own print job (separate
    /// spooler job per copy) instead of one job with CopyCount.</summary>
    public bool SeparateJobPerCopy { get; set; }
    /// <summary>Conditional printing rule key: Always, SaleOnly,
    /// ReturnOnly, PaidInFull, HasDiscount, HasChange, CreditOnly.
    /// Evaluated against the document facts at print time.</summary>
    public string PrintCondition { get; set; } = "Always";
    /// <summary>Page type: Sheet, Roll, Label or Custom. Derived
    /// from the paper when empty; stored so a custom size can be
    /// declared a roll/sheet explicitly.</summary>
    public string PageType { get; set; } = string.Empty;
    /// <summary>Free page name shown in the designer/summary and
    /// used as the print job name suffix when set.</summary>
    public string PageName { get; set; } = string.Empty;
    /// <summary>Print direction: Auto (follow UI language),
    /// LTR or RTL, independent of the window direction.</summary>
    public string Direction { get; set; } = "Auto";
    /// <summary>Continuous roll printing: page height is a design
    /// length, output is not paginated to sheet breaks and the
    /// cut flag applies after the job.</summary>
    public bool RollPrinting { get; set; }
    /// <summary>Large design-canvas height (mm) used while
    /// designing long receipts; printing uses HeightMm. 0 = same
    /// as HeightMm.</summary>
    public double DesignHeightMm { get; set; }
    /// <summary>Optional background image embedded (base64) in the
    /// design so it travels inside the encrypted design file;
    /// rendered faintly behind the content. Capped in Normalized.</summary>
    public string BackgroundImageBase64 { get; set; } = string.Empty;
    public bool RepeatHeader { get; set; } = true;
    public bool RepeatFooter { get; set; } = true;
    public bool ShowPageNumbers { get; set; } = true;

    /// <summary>Thermal roll: ask the printer to cut after the job
    /// where the driver supports it (recorded in the print ticket
    /// path; harmless on sheet printers).</summary>
    public bool ThermalCut { get; set; } = true;

    /// <summary>Adhesive label roll: labels across one row.</summary>
    public int LabelColumns { get; set; } = 1;
    public double LabelGapMm { get; set; } = 2;

    public bool IsThermal => PaperKey is PaperThermal58 or PaperThermal80 or PaperRoll72 or PaperRoll48;
    public bool IsRoll => RollPrinting || IsThermal || IsLabelRoll ||
        string.Equals(PageType, "Roll", StringComparison.OrdinalIgnoreCase);
    public bool IsLabelRoll => PaperKey == PaperLabelRoll;

    public static PageSetup Default() => new();

    public static PageSetup ForPaper(string paperKey)
    {
        var key = NormalizePaperKey(paperKey);
        return key switch
        {
            PaperA5 => new() { PaperKey = key, WidthMm = 148, HeightMm = 210 },
            PaperA3 => new() { PaperKey = key, WidthMm = 297, HeightMm = 420 },
            PaperLetter => new() { PaperKey = key, WidthMm = 216, HeightMm = 279 },
            PaperLegal => new() { PaperKey = key, WidthMm = 216, HeightMm = 356 },
            PaperThermal58 => new()
            {
                PaperKey = key, WidthMm = 58, HeightMm = 297,
                MarginTopMm = 3, MarginBottomMm = 3, MarginLeftMm = 3, MarginRightMm = 3,
                ShowPageNumbers = false
            },
            PaperThermal80 => new()
            {
                PaperKey = key, WidthMm = 80, HeightMm = 297,
                MarginTopMm = 3, MarginBottomMm = 3, MarginLeftMm = 3, MarginRightMm = 3,
                ShowPageNumbers = false
            },
            PaperRoll72 => new()
            {
                PaperKey = key, WidthMm = 72, HeightMm = 280,
                MarginTopMm = 3, MarginBottomMm = 3, MarginLeftMm = 3, MarginRightMm = 3,
                ShowPageNumbers = false, RollPrinting = true, PageType = "Roll"
            },
            PaperRoll48 => new()
            {
                PaperKey = key, WidthMm = 48, HeightMm = 210,
                MarginTopMm = 3, MarginBottomMm = 3, MarginLeftMm = 3, MarginRightMm = 3,
                ShowPageNumbers = false, RollPrinting = true, PageType = "Roll"
            },
            PaperLabelRoll => new()
            {
                PaperKey = key, WidthMm = 50, HeightMm = 30,
                MarginTopMm = 2, MarginBottomMm = 2, MarginLeftMm = 2, MarginRightMm = 2,
                ShowPageNumbers = false, RepeatHeader = false, RepeatFooter = false
            },
            PaperCustom => new() { PaperKey = key, WidthMm = 210, HeightMm = 297 },
            _ => new() { PaperKey = PaperA4, WidthMm = 210, HeightMm = 297 }
        };
    }

    public static string NormalizePaperKey(string? paperKey)
    {
        var key = (paperKey ?? string.Empty).Trim().ToUpperInvariant().Replace(" ", string.Empty);
        return key switch
        {
            "A4" => PaperA4,
            "A5" => PaperA5,
            "A3" => PaperA3,
            "LETTER" => PaperLetter,
            "LEGAL" => PaperLegal,
            "THERMAL58" or "ROLL58" => PaperThermal58,
            "THERMAL80" or "ROLL80" => PaperThermal80,
            "ROLL72X280" or "ROLL72" or "72X280" => PaperRoll72,
            "ROLL48X210" or "ROLL48" or "48X210" => PaperRoll48,
            "LABELROLL" or "LABEL" or "ADHESIVE" => PaperLabelRoll,
            "CUSTOM" => PaperCustom,
            _ => PaperA4
        };
    }

    public static IReadOnlyList<string> PaperKeys { get; } = new[]
    {
        PaperA4, PaperA5, PaperA3, PaperLetter, PaperLegal,
        PaperThermal58, PaperThermal80, PaperRoll72, PaperRoll48, PaperLabelRoll, PaperCustom
    };

    /// <summary>Clamps every value into a printable range; invalid
    /// stored setups degrade to safe paper instead of breaking
    /// printing.</summary>
    public PageSetup Normalized()
    {
        PaperKey = NormalizePaperKey(PaperKey);
        if (PaperKey is PaperA4 or PaperA5 or PaperA3 or PaperLetter or PaperLegal
            or PaperRoll72 or PaperRoll48)
        {
            // Fixed-size papers, including the 7.20x28 cm and
            // 4.80x21 cm receipt rolls: both dimensions are the
            // preset, so a setup that only names the paper (or a
            // stored default 210x297) round-trips to the preset
            // size instead of keeping a stale sheet height.
            var preset = ForPaper(PaperKey);
            WidthMm = preset.WidthMm;
            HeightMm = preset.HeightMm;
        }
        else if (IsThermal)
        {
            // Continuous thermal roll (58/80): width is fixed by
            // the roll; page length stays editable.
            WidthMm = ForPaper(PaperKey).WidthMm;
        }
        WidthMm = Clamp(WidthMm, 20, 1000, 210);
        HeightMm = Clamp(HeightMm, 20, 2000, 297);
        MarginTopMm = Clamp(MarginTopMm, 0, 100, 10);
        MarginBottomMm = Clamp(MarginBottomMm, 0, 100, 10);
        MarginLeftMm = Clamp(MarginLeftMm, 0, 100, 10);
        MarginRightMm = Clamp(MarginRightMm, 0, 100, 10);
        ScalePercent = Clamp(ScalePercent, 25, 200, 100);
        Copies = Math.Clamp(Copies, 1, 99);
        LabelColumns = Math.Clamp(LabelColumns, 1, 12);
        LabelGapMm = Clamp(LabelGapMm, 0, 50, 2);
        PrinterName = (PrinterName ?? string.Empty).Trim();
        if (PrinterName.Length > 200) PrinterName = PrinterName[..200];
        PageName = (PageName ?? string.Empty).Trim();
        if (PageName.Length > 100) PageName = PageName[..100];
        PrintCondition = NormalizeChoice(PrintCondition, PrintConditions, "Always");
        Direction = NormalizeChoice(Direction, Directions, "Auto");
        PageType = string.IsNullOrWhiteSpace(PageType)
            ? IsThermal ? "Roll" : IsLabelRoll ? "Label" : PaperKey == PaperCustom ? "Custom" : "Sheet"
            : NormalizeChoice(PageType, PageTypes, "Sheet");
        if (IsThermal) RollPrinting = true;
        DesignHeightMm = DesignHeightMm <= 0 ? 0 : Clamp(DesignHeightMm, HeightMm, 5000, 0);
        BackgroundImageBase64 = (BackgroundImageBase64 ?? string.Empty).Trim();
        // ~2 MB of image bytes; an oversized/invalid payload is
        // dropped rather than bloating every design export.
        if (BackgroundImageBase64.Length > 2_800_000 || !IsBase64(BackgroundImageBase64))
            BackgroundImageBase64 = string.Empty;
        return this;
    }

    private static double Clamp(double value, double min, double max, double fallback)
        => double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

    internal static string NormalizeChoice(string? value, string[] allowed, string fallback)
    {
        var v = (value ?? string.Empty).Trim();
        foreach (var a in allowed)
            if (string.Equals(v, a, StringComparison.OrdinalIgnoreCase))
                return a;
        return fallback;
    }

    private static bool IsBase64(string value)
    {
        if (value.Length == 0) return true;
        try { _ = Convert.FromBase64String(value); return true; }
        catch (FormatException) { return false; }
    }

    /// <summary>Custom size in centimetres (the unit receipt
    /// rolls are specified in, e.g. 7.20 x 28 cm). Stored as mm.</summary>
    public (double WidthCm, double HeightCm) SizeCm => (WidthMm / 10.0, HeightMm / 10.0);

    public static PageSetup CustomCm(double widthCm, double heightCm, bool landscape = false)
        => new PageSetup
        {
            PaperKey = PaperCustom,
            WidthMm = widthCm * 10.0,
            HeightMm = heightCm * 10.0,
            Landscape = landscape,
            PageType = "Custom"
        }.Normalized();

    /// <summary>Design-canvas size: the large design height when
    /// set, so long receipts can be designed without the print
    /// page length clipping the canvas.</summary>
    public Size DesignSizeDip()
    {
        Normalized();
        var h = DesignHeightMm > 0 ? DesignHeightMm : HeightMm;
        var w = MmToDip(WidthMm);
        var hd = MmToDip(h);
        if (Landscape && !IsThermal && !IsLabelRoll)
            (w, hd) = (hd, w);
        return new Size(w, hd);
    }

    public static double MmToDip(double mm) => Math.Max(0, mm) * 96.0 / 25.4;
    public static double DipToMm(double dip) => Math.Max(0, dip) * 25.4 / 96.0;

    /// <summary>Page size in WPF device-independent units. Thermal
    /// rolls use their roll width with a long page; the cut flag
    /// travels with the setup for the print-ticket path.</summary>
    public Size SizeDip()
    {
        Normalized();
        var w = MmToDip(WidthMm);
        var h = MmToDip(HeightMm);
        if (Landscape && !IsLabelRoll &&
            (!IsThermal || PaperKey is PaperRoll72 or PaperRoll48))
            (w, h) = (h, w);
        return new Size(w, h);
    }

    public Thickness MarginDip() => new(
        MmToDip(MarginLeftMm), MmToDip(MarginTopMm),
        MmToDip(MarginRightMm), MmToDip(MarginBottomMm));

    /// <summary>Encodes the setup into the report PageSize string
    /// contract (reports persist PageSize/MarginMm/IsLandscape).</summary>
    public string ToReportPageSize()
    {
        Normalized();
        var inv = CultureInfo.InvariantCulture;
        return PaperKey switch
        {
            PaperCustom => $"CUSTOM:{WidthMm.ToString("0.##", inv)}x{HeightMm.ToString("0.##", inv)}",
            PaperLabelRoll => $"LABEL:{WidthMm.ToString("0.##", inv)}x{HeightMm.ToString("0.##", inv)}x{LabelColumns}x{LabelGapMm.ToString("0.##", inv)}",
            PaperThermal58 or PaperThermal80 or PaperRoll72 or PaperRoll48 => $"{PaperKey}:{HeightMm.ToString("0.##", inv)}",
            PaperLetter => "Letter",
            _ => PaperKey
        };
    }

    public static PageSetup FromReportPageSize(string? pageSize, double marginMm, bool landscape)
    {
        var raw = (pageSize ?? "A4").Trim();
        var upper = raw.ToUpperInvariant();
        PageSetup setup;
        if (upper.StartsWith("CUSTOM:", StringComparison.Ordinal))
        {
            setup = ForPaper(PaperCustom);
            var parts = raw[7..].Split('x', 'X');
            if (parts.Length == 2 &&
                double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var w) &&
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var h))
            {
                setup.WidthMm = w;
                setup.HeightMm = h;
            }
        }
        else if (upper.StartsWith("LABEL:", StringComparison.Ordinal))
        {
            setup = ForPaper(PaperLabelRoll);
            var parts = raw[6..].Split('x', 'X');
            if (parts.Length >= 2 &&
                double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var w) &&
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var h))
            {
                setup.WidthMm = w;
                setup.HeightMm = h;
            }
            if (parts.Length >= 3 && int.TryParse(parts[2], out var cols))
                setup.LabelColumns = cols;
            if (parts.Length >= 4 &&
                double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var gap))
                setup.LabelGapMm = gap;
        }
        else if (upper.StartsWith(PaperThermal58, StringComparison.Ordinal) ||
                 upper.StartsWith(PaperThermal80, StringComparison.Ordinal) ||
                 upper.StartsWith(PaperRoll72, StringComparison.Ordinal) ||
                 upper.StartsWith(PaperRoll48, StringComparison.Ordinal))
        {
            // ToReportPageSize writes "KEY:heightMm" for every roll;
            // parse the key before the colon (a bare ForPaper on
            // "ROLL72X280:280" would degrade to A4).
            setup = ForPaper(upper.Split(':')[0]);
            var colon = raw.IndexOf(':');
            if (colon >= 0 &&
                double.TryParse(raw[(colon + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var h))
                setup.HeightMm = h;
        }
        else
        {
            setup = ForPaper(upper);
        }
        setup.MarginTopMm = setup.MarginBottomMm = setup.MarginLeftMm = setup.MarginRightMm =
            marginMm > 0 ? marginMm : setup.MarginTopMm;
        setup.Landscape = landscape;
        return setup.Normalized();
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    public string ToJson() => JsonSerializer.Serialize(Normalized(), JsonOptions);

    public static PageSetup? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            // A receipt-design payload nests the page setup.
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("PageSetup", out var nested) &&
                nested.ValueKind == JsonValueKind.Object)
                return JsonSerializer.Deserialize<PageSetup>(nested.GetRawText(), JsonOptions)?.Normalized();
            return JsonSerializer.Deserialize<PageSetup>(json, JsonOptions)?.Normalized();
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>One printable window/document kind in the unified
/// print designer. The extension is specific to this window: a
/// design file for another window carries a different extension
/// and a different embedded target key, and import refuses it.</summary>
public sealed record PrnTgt(
    string Key,
    DesignFileSvc.Kind Family,
    string Extension,
    string LangKey,
    string? DocKindKey = null,
    string Category = "Report")
{
    public string Filter => $"ShouTech design (*{Extension})|*{Extension}";
}

public static class PrnTgts
{
    public static PrnTgt SalesInvoice { get; } = new("SALES_INVOICE", DesignFileSvc.Kind.Invoice, ".ssi", "InvDesigner.KindSalesInvoice", "SALES_INVOICE");
    public static PrnTgt PurchaseInvoice { get; } = new("PURCHASE_INVOICE", DesignFileSvc.Kind.Invoice, ".psi", "InvDesigner.KindPurchaseInvoice", "PURCHASE_INVOICE");
    public static PrnTgt SalesReturn { get; } = new("SALES_RETURN", DesignFileSvc.Kind.Invoice, ".ssr", "InvDesigner.KindSalesReturn", "SALES_RETURN");
    public static PrnTgt PurchaseReturn { get; } = new("PURCHASE_RETURN", DesignFileSvc.Kind.Invoice, ".psr", "InvDesigner.KindPurchaseReturn", "PURCHASE_RETURN");
    public static PrnTgt StockEntry { get; } = new("STOCK_ENTRY", DesignFileSvc.Kind.Invoice, ".sen", "InvDesigner.KindStockEntry", "STOCK_ENTRY");
    public static PrnTgt StockExit { get; } = new("STOCK_EXIT", DesignFileSvc.Kind.Invoice, ".sxt", "InvDesigner.KindStockExit", "STOCK_EXIT");
    public static PrnTgt JournalVoucher { get; } = new("JOURNAL_VOUCHER", DesignFileSvc.Kind.Invoice, ".jrn", "PrintDesigner.JournalVoucher");
    public static PrnTgt CashVoucher { get; } = new("CASH_VOUCHER", DesignFileSvc.Kind.Invoice, ".csh", "PrintDesigner.CashVoucher");
    public static PrnTgt ChequeForm { get; } = new("CHEQUE_FORM", DesignFileSvc.Kind.Invoice, ".chq", "PrintDesigner.ChequeForm");
    public static PrnTgt PosReceipt { get; } = new("POS_RECEIPT", DesignFileSvc.Kind.Invoice, ".por", "PrintDesigner.PosReceipt");
    public static PrnTgt PosCashReport { get; } = new("POS_CASH_REPORT", DesignFileSvc.Kind.Report, ".pcr", "PrintDesigner.PosCashReport");
    public static PrnTgt PosPerformanceReport { get; } = new("POS_PERFORMANCE_REPORT", DesignFileSvc.Kind.Report, ".ppf", "PrintDesigner.PosPerformanceReport");
    public static PrnTgt PosSessionReport { get; } = new("POS_SESSION_REPORT", DesignFileSvc.Kind.Report, ".pss", "PrintDesigner.PosSessionReport");
    public static PrnTgt CustomReport { get; } = new("CUSTOM_REPORT", DesignFileSvc.Kind.Report, ".crp", "PrintDesigner.CustomReport");
    public static PrnTgt BarcodeLabel { get; } = new("BARCODE_LABEL", DesignFileSvc.Kind.Label, ".lbl", "PrintDesigner.BarcodeLabel", null, "Label");

    // Every window TYPE designs its own printable form (owner
    // 2026-12-18): cards, vouchers, orders and statements each
    // carry their OWN extension, so a design file for one window
    // type is refused by every other type on import.
    public static PrnTgt ItemCard { get; } = new("ITEM_CARD", DesignFileSvc.Kind.Report, ".itm", "PrintDesigner.ItemCard", null, "Card");
    public static PrnTgt CustomerCard { get; } = new("CUSTOMER_CARD", DesignFileSvc.Kind.Report, ".cus", "PrintDesigner.CustomerCard", null, "Card");
    public static PrnTgt SupplierCard { get; } = new("SUPPLIER_CARD", DesignFileSvc.Kind.Report, ".sup", "PrintDesigner.SupplierCard", null, "Card");
    public static PrnTgt AccountCard { get; } = new("ACCOUNT_CARD", DesignFileSvc.Kind.Report, ".acc", "PrintDesigner.AccountCard", null, "Card");
    public static PrnTgt WarehouseCard { get; } = new("WAREHOUSE_CARD", DesignFileSvc.Kind.Report, ".whc", "PrintDesigner.WarehouseCard", null, "Card");
    public static PrnTgt ClassCard { get; } = new("CLASS_CARD", DesignFileSvc.Kind.Report, ".cls", "PrintDesigner.ClassCard", null, "Card");
    public static PrnTgt ItemsGroupCard { get; } = new("ITEMS_GROUP_CARD", DesignFileSvc.Kind.Report, ".grp", "PrintDesigner.ItemsGroupCard", null, "Card");
    public static PrnTgt AssetCard { get; } = new("ASSET_CARD", DesignFileSvc.Kind.Report, ".ast", "PrintDesigner.AssetCard", null, "Card");
    public static PrnTgt EmployeeCard { get; } = new("EMPLOYEE_CARD", DesignFileSvc.Kind.Report, ".emp", "PrintDesigner.EmployeeCard", null, "Card");
    public static PrnTgt CostCenterCard { get; } = new("COST_CENTER_CARD", DesignFileSvc.Kind.Report, ".cct", "PrintDesigner.CostCenterCard", null, "Card");
    public static PrnTgt BankCard { get; } = new("BANK_CARD", DesignFileSvc.Kind.Report, ".bnk", "PrintDesigner.BankCard", null, "Card");
    public static PrnTgt CurrencyCard { get; } = new("CURRENCY_CARD", DesignFileSvc.Kind.Report, ".cur", "PrintDesigner.CurrencyCard", null, "Card");
    public static PrnTgt RepCard { get; } = new("REP_CARD", DesignFileSvc.Kind.Report, ".rep", "PrintDesigner.RepCard", null, "Card");
    public static PrnTgt ReceiptVoucher { get; } = new("RECEIPT_VOUCHER", DesignFileSvc.Kind.Invoice, ".rcv", "PrintDesigner.ReceiptVoucher", null, "Voucher");
    public static PrnTgt PaymentVoucher { get; } = new("PAYMENT_VOUCHER", DesignFileSvc.Kind.Invoice, ".pay", "PrintDesigner.PaymentVoucher", null, "Voucher");
    public static PrnTgt SalesOrder { get; } = new("SALES_ORDER", DesignFileSvc.Kind.Invoice, ".sor", "PrintDesigner.SalesOrder", null, "Order");
    public static PrnTgt PurchaseOrder { get; } = new("PURCHASE_ORDER", DesignFileSvc.Kind.Invoice, ".puo", "PrintDesigner.PurchaseOrder", null, "Order");
    public static PrnTgt Quotation { get; } = new("QUOTATION", DesignFileSvc.Kind.Invoice, ".quo", "PrintDesigner.Quotation", null, "Order");
    public static PrnTgt DeliveryNote { get; } = new("DELIVERY_NOTE", DesignFileSvc.Kind.Invoice, ".dlv", "PrintDesigner.DeliveryNote", null, "Order");
    public static PrnTgt GoodsReceipt { get; } = new("GOODS_RECEIPT", DesignFileSvc.Kind.Invoice, ".grn", "PrintDesigner.GoodsReceipt", null, "Order");
    public static PrnTgt ManufacturingOrder { get; } = new("MANUFACTURING_ORDER", DesignFileSvc.Kind.Invoice, ".mfg", "PrintDesigner.ManufacturingOrder", null, "Order");
    public static PrnTgt StockTransfer { get; } = new("STOCK_TRANSFER", DesignFileSvc.Kind.Invoice, ".stt", "PrintDesigner.StockTransfer", null, "Order");
    public static PrnTgt Stocktaking { get; } = new("STOCKTAKING", DesignFileSvc.Kind.Report, ".stk", "PrintDesigner.Stocktaking", null, "Report");
    public static PrnTgt CustomerStatement { get; } = new("CUSTOMER_STATEMENT", DesignFileSvc.Kind.Report, ".cst", "PrintDesigner.CustomerStatement", null, "Statement");
    public static PrnTgt SupplierStatement { get; } = new("SUPPLIER_STATEMENT", DesignFileSvc.Kind.Report, ".sst", "PrintDesigner.SupplierStatement", null, "Statement");
    public static PrnTgt AccountStatement { get; } = new("ACCOUNT_STATEMENT", DesignFileSvc.Kind.Report, ".stm", "PrintDesigner.AccountStatement", null, "Statement");
    public static PrnTgt TrialBalance { get; } = new("TRIAL_BALANCE", DesignFileSvc.Kind.Report, ".trb", "PrintDesigner.TrialBalance", null, "Report");
    public static PrnTgt BalanceSheet { get; } = new("BALANCE_SHEET", DesignFileSvc.Kind.Report, ".bls", "PrintDesigner.BalanceSheet", null, "Report");
    public static PrnTgt IncomeStatement { get; } = new("INCOME_STATEMENT", DesignFileSvc.Kind.Report, ".inc", "PrintDesigner.IncomeStatement", null, "Report");
    public static PrnTgt TaxReport { get; } = new("TAX_REPORT", DesignFileSvc.Kind.Report, ".tax", "PrintDesigner.TaxReport", null, "Report");
    public static PrnTgt Payslip { get; } = new("PAYSLIP", DesignFileSvc.Kind.Report, ".psl", "PrintDesigner.Payslip", null, "Card");
    public static PrnTgt PriceList { get; } = new("PRICE_LIST", DesignFileSvc.Kind.Report, ".prl", "PrintDesigner.PriceList", null, "Report");
    public static PrnTgt PosInvoice { get; } = new("POS_INVOICE", DesignFileSvc.Kind.Invoice, ".pos", "PrintDesigner.PosInvoice", null, "Invoice");

    public static IReadOnlyList<PrnTgt> All { get; } = new[]
    {
        SalesInvoice, PurchaseInvoice, SalesReturn, PurchaseReturn,
        StockEntry, StockExit, JournalVoucher, CashVoucher, ChequeForm,
        PosReceipt, PosInvoice, PosCashReport, PosPerformanceReport, PosSessionReport,
        CustomReport, BarcodeLabel,
        ItemCard, CustomerCard, SupplierCard, AccountCard, WarehouseCard,
        ClassCard, ItemsGroupCard, AssetCard, EmployeeCard, CostCenterCard,
        BankCard, CurrencyCard, RepCard,
        ReceiptVoucher, PaymentVoucher,
        SalesOrder, PurchaseOrder, Quotation, DeliveryNote, GoodsReceipt,
        ManufacturingOrder, StockTransfer, Stocktaking,
        CustomerStatement, SupplierStatement, AccountStatement,
        TrialBalance, BalanceSheet, IncomeStatement, TaxReport, Payslip, PriceList
    };

    public static PrnTgt? ByKey(string? key)
        => All.FirstOrDefault(t => string.Equals(t.Key, key, StringComparison.OrdinalIgnoreCase));

    public static PrnTgt ForInvoiceKind(string docKindKey)
        => All.FirstOrDefault(t => string.Equals(t.DocKindKey, docKindKey, StringComparison.OrdinalIgnoreCase))
           ?? SalesInvoice;

    /// <summary>The POS report target for a built-in POS report
    /// key, or null for non-POS reports. POS reports print through
    /// XptServ/RptRend, which resolves the target's stored page
    /// setup (thermal roll or sheet) at print/PDF time.</summary>
    public static PrnTgt? ForPosReportKey(string? reportKey) => reportKey?.Trim() switch
    {
        "POS.POSCashReport" => PosCashReport,
        "POS.Performance" => PosPerformanceReport,
        "POS.ZReport" => PosSessionReport,
        _ => null
    };

    /// <summary>Owner 2026-12-23: every design extension is
    /// exactly three letters, special to its window type. Derived
    /// targets encode their key hash in three letters; the embedded
    /// target key inside the encrypted file still refuses another
    /// window's design even if two derived codes ever collide.</summary>
    internal static string ThreeLetterExtension(string key)
    {
        var hash = 5381;
        foreach (var c in key.ToUpperInvariant())
            hash = ((hash << 5) + hash) ^ c;
        var value = (hash & 0x7FFFFFFF) % (26 * 26 * 26);
        var chars = new char[3];
        for (var i = 2; i >= 0; i--)
        {
            chars[i] = (char)('a' + value % 26);
            value /= 26;
        }
        return "." + new string(chars);
    }

    /// <summary>The target for one base report. The extension is
    /// derived from the report key so a design file for another
    /// report is refused by extension and by embedded target.</summary>
    public static PrnTgt ForReport(string? reportKey)
    {
        var key = string.IsNullOrWhiteSpace(reportKey) ? "CUSTOM_REPORT" : reportKey.Trim();
        return new PrnTgt("REPORT:" + key.ToUpperInvariant(), DesignFileSvc.Kind.Report,
            ThreeLetterExtension("REPORT:" + key.ToUpperInvariant()),
            "PrintDesigner.CustomReport");
    }

    /// <summary>Window class -> its design target. Every window
    /// not listed here still gets its own derived target from
    /// <see cref="ForWindow"/>, so the designer entry works from
    /// literally every program window.</summary>
    private static readonly Dictionary<string, PrnTgt> ByWindowClass =
        new Dictionary<string, PrnTgt>(StringComparer.OrdinalIgnoreCase)
        {
            ["MatCard"] = ItemCard, ["CstCard"] = CustomerCard,
            ["NewCustWin"] = CustomerCard, ["AccCard"] = AccountCard,
            ["CoaWin"] = AccountCard, ["WhsWin"] = WarehouseCard,
            ["ClsWin"] = ClassCard, ["MatGroupWin"] = ItemsGroupCard,
            ["AssetWin"] = AssetCard, ["HrEmployeeWin"] = EmployeeCard,
            ["CcCard"] = CostCenterCard, ["BnkCard"] = BankCard,
            ["CurCard"] = CurrencyCard, ["RepCard"] = RepCard,
            ["PayRecWin"] = ReceiptVoucher, ["JrnWin"] = JournalVoucher,
            ["CshWin"] = CashVoucher, ["ChqWin"] = ChequeForm,
            ["OrdWin"] = SalesOrder, ["PurOrdersWin"] = PurchaseOrder,
            ["SalesDeliveryWin"] = DeliveryNote, ["MfgWin"] = ManufacturingOrder,
            ["CustStmtWin"] = CustomerStatement, ["SupStatementWin"] = SupplierStatement,
            ["AccStmtWin"] = AccountStatement, ["TrialBalanceWin"] = TrialBalance,
            ["BalSheetWin"] = BalanceSheet, ["IncStmtWin"] = IncomeStatement,
            ["TaxReportWin"] = TaxReport, ["HrPayslipWin"] = Payslip,
            ["PriceListWin"] = PriceList, ["PosWin"] = PosInvoice,
            ["PosSalesWin"] = PosInvoice, ["CustomReportsWin"] = CustomReport,
            ["BcdGenWin"] = BarcodeLabel, ["BcdDesWin"] = BarcodeLabel,
            ["InvoiceWin"] = SalesInvoice, ["SalesReturnWin"] = SalesReturn,
            ["PurchaseReturnWin"] = PurchaseReturn,
            ["PosCashRptWin"] = PosCashReport, ["PosPerfRptWin"] = PosPerformanceReport,
            ["PosZReportWin"] = PosSessionReport
        };

    /// <summary>The design target bound to one window: its mapped
    /// window-type target when known, otherwise a derived target
    /// whose key and extension are specific to that window class
    /// (deterministic hash suffix keeps extensions distinct).
    /// Import refuses another window's file by extension AND by
    /// the embedded target key, renamed files included.</summary>
    public static PrnTgt ForWindow(string? windowClassName)
    {
        var name = string.IsNullOrWhiteSpace(windowClassName)
            ? "Window" : windowClassName.Trim();
        if (ByWindowClass.TryGetValue(name, out var mapped))
            return mapped;
        return new PrnTgt("WINDOW:" + name.ToUpperInvariant(),
            DesignFileSvc.Kind.Report,
            ThreeLetterExtension("WINDOW:" + name.ToUpperInvariant()),
            "PrintDesigner.WindowDesign", null, "Window");
    }
}

/// <summary>Dataset variables offered by the designer for one
/// target category: the fields that window's print dataset
/// actually carries, grouped for the variables tree.</summary>
public static class PrnVars
{
    public static IReadOnlyList<RcptVar> ForTarget(PrnTgt target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return target.Category switch
        {
            "Card" => Card,
            "Voucher" => Voucher,
            "Order" => Order,
            "Statement" => Statement,
            "Label" => Label,
            "Invoice" => RcptVars.All,
            _ => Report
        };
    }

    private static RcptVar V(string cls, string key) => new(cls, key);

    public static IReadOnlyList<RcptVar> Card { get; } = new[]
    {
        V("Company", "CompanyName"), V("System", "PrintDate"),
        V("Card", "Code"), V("Card", "Name"), V("Card", "NameAr"),
        V("Card", "Barcode"), V("Card", "Unit"), V("Card", "Price"),
        V("Card", "Balance"), V("Card", "Phone"), V("Card", "Address"),
        V("Card", "TaxNo"), V("Card", "Notes")
    };

    public static IReadOnlyList<RcptVar> Voucher { get; } = new[]
    {
        V("Company", "CompanyName"), V("System", "PrintDate"),
        V("Voucher", "Number"), V("Voucher", "Date"), V("Voucher", "Account"),
        V("Voucher", "Party"), V("Voucher", "Amount"), V("Voucher", "AmountWords"),
        V("Voucher", "Currency"), V("Voucher", "Description"),
        V("Voucher", "CostCenter"), V("System", "PageNumber"),
        V("System", "TotalPages"), V("User", "CreatedBy")
    };

    public static IReadOnlyList<RcptVar> Order { get; } = new[]
    {
        V("Company", "CompanyName"), V("System", "PrintDate"),
        V("Order", "Number"), V("Order", "Date"), V("Order", "Party"),
        V("Order", "Warehouse"), V("Order", "Items"), V("Order", "SubTotal"),
        V("Order", "TaxTotal"), V("Order", "GrandTotal"), V("Order", "AmountWords"),
        V("System", "PageNumber"), V("System", "TotalPages"), V("Order", "Terms")
    };

    public static IReadOnlyList<RcptVar> Statement { get; } = new[]
    {
        V("Company", "CompanyName"), V("System", "PrintDate"),
        V("Statement", "Party"), V("Statement", "FromDate"),
        V("Statement", "ToDate"), V("Statement", "OpeningBalance"),
        V("Statement", "Movements"), V("Statement", "ClosingBalance"),
        V("Statement", "Currency")
    };

    // Full label dataset (owner Phenix print-editor photos
    // 2026-12-30): company, item and price cubes, not five fields.
    public static IReadOnlyList<RcptVar> Label { get; } =
        LabelDesign.Variables.Select(v => new RcptVar(
            v.Key.StartsWith("COMPANY_", StringComparison.Ordinal) || v.Key is "CURRENCY" or "BRANCH"
                ? "Company"
                : v.Key.Contains("PRICE", StringComparison.Ordinal) || v.Key == "TAX_RATE"
                    ? "Prices" : "Label",
            v.Key, v.CaptionKey)).ToArray();

    public static IReadOnlyList<RcptVar> Report { get; } = new[]
    {
        V("Company", "CompanyName"), V("Company", "CompanyAddress"),
        V("System", "PrintDate"), V("System", "PrintTime"),
        V("Report", "Title"), V("Report", "FilterSummary"),
        V("Report", "Columns"), V("Report", "Totals"),
        V("Report", "PageNumber"), V("Report", "TotalPages"), V("User", "CreatedBy")
    };
}

/// <summary>Document facts conditional printing evaluates.</summary>
public sealed record PrintFacts(
    bool IsReturn, bool PaidInFull, bool HasDiscount, bool HasChange, bool IsCredit);

public static class PrintConditions
{
    public static IReadOnlyList<string> All { get; } = new[]
        { "Always", "SaleOnly", "ReturnOnly", "PaidInFull", "HasDiscount", "HasChange", "CreditOnly" };

    public static bool ShouldPrint(PageSetup? setup, PrintFacts facts)
    {
        var condition = (setup ?? PageSetup.Default()).Normalized().PrintCondition;
        return condition switch
        {
            "SaleOnly" => !facts.IsReturn,
            "ReturnOnly" => facts.IsReturn,
            "PaidInFull" => facts.PaidInFull,
            "HasDiscount" => facts.HasDiscount,
            "HasChange" => facts.HasChange,
            "CreditOnly" => facts.IsCredit,
            _ => true
        };
    }
}

/// <summary>One element of a POS receipt design, in print order.
/// Kinds: AutoText (a variable from the catalog, optionally
/// labelled), Text (free text), Line (separator rule), Items (the
/// items table), Summary (subtotal/discount/total/paid/change),
/// Payments (split payment details). This is the element model
/// the unified designer edits for the POS receipt target; it is
/// persisted inside the same doc_designs row / encrypted design
/// file as the page setup, never a parallel designer.</summary>
public sealed class RcptEl
{
    public string Kind { get; set; } = "Text";
    public string VariableKey { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    /// <summary>AutoText: print "Label: value" using the variable's
    /// localized label. Off prints the value alone (company name).</summary>
    public bool ShowLabel { get; set; } = true;
    public bool Visible { get; set; } = true;
    public bool Bold { get; set; }
    public bool Center { get; set; }
    public double FontSize { get; set; } = 11;
}

/// <summary>One column of the receipt items table (table-info tab).</summary>
public sealed class RcptCol
{
    public string FieldKey { get; set; } = string.Empty;
    public string Caption { get; set; } = string.Empty;
    public double Width { get; set; } = 1;
    public bool Visible { get; set; } = true;
}

/// <summary>
/// The POS receipt design: page setup + ordered elements + items
/// table columns + terms. Serialized into the POS_RECEIPT
/// doc_designs payload and the encrypted .stpor design file.
/// Legacy payloads that are a bare PageSetup JSON still load
/// (page setup kept, default elements supplied).
/// </summary>
public sealed class RcptDes
{
    public int Version { get; set; } = 1;
    public string Name { get; set; } = "POS receipt";
    public PageSetup PageSetup { get; set; } = PageSetup.ForPaper(PageSetup.PaperThermal80);
    public List<RcptEl> Elements { get; set; } = DefaultElements();
    public List<RcptCol> ItemColumns { get; set; } = DefaultItemColumns();
    /// <summary>General terms printed after the summary.</summary>
    public string TermsText { get; set; } = string.Empty;
    /// <summary>Exchange / return terms printed after the terms.</summary>
    public string ExchangeReturnTerms { get; set; } = string.Empty;

    public static List<RcptCol> DefaultItemColumns() => new()
    {
        new() { FieldKey = "LineNo", Caption = "#", Width = 0.4 },
        new() { FieldKey = "Description", Caption = "Item", Width = 2.2 },
        new() { FieldKey = "Unit", Caption = "Unit", Width = 0.7 },
        new() { FieldKey = "Qty", Caption = "Qty", Width = 0.7 },
        new() { FieldKey = "UnitPrice", Caption = "Price", Width = 1 },
        new() { FieldKey = "LineTotal", Caption = "Total", Width = 1 }
    };

    public static IReadOnlyList<string> ItemFieldKeys { get; } = new[]
    {
        "LineNo", "ItemCode", "Description", "Unit", "Qty",
        "UnitPrice", "DiscountPct", "LineDiscount", "TaxRate",
        "LineSubtotal", "LineTax", "LineTotal", "WarehouseName"
    };

    private static RcptEl Auto(string key, bool label = true, bool bold = false,
        bool center = false, double size = 11) => new()
        {
            Kind = "AutoText", VariableKey = key, ShowLabel = label,
            Bold = bold, Center = center, FontSize = size
        };

    public static List<RcptEl> DefaultElements() => new()
    {
        Auto("CompanyName", label: false, bold: true, center: true, size: 15),
        Auto("CompanyContact", label: false, center: true),
        Auto("ReceiptTitle", label: false, bold: true, center: true),
        new() { Kind = "Line" },
        Auto("BillNo"),
        Auto("InvoiceDate"),
        Auto("InvoiceTime"),
        Auto("PaymentMethod"),
        Auto("Account"),
        Auto("Customer"),
        Auto("CustomerMobile"),
        Auto("SessionNo"),
        Auto("Cashier"),
        new() { Kind = "Line" },
        new() { Kind = "Items" },
        new() { Kind = "Line" },
        new() { Kind = "Summary" },
        new() { Kind = "Payments" },
        Auto("Change", bold: true, size: 12),
        new() { Kind = "Line" },
        Auto("Terms", label: false, center: true),
        Auto("ExchangeReturnTerms", label: false, center: true),
        Auto("Thanks", label: false, bold: true, center: true)
    };

    public RcptDes Normalized()
    {
        Version = 1;
        Name = string.IsNullOrWhiteSpace(Name) ? "POS receipt" : Name.Trim();
        PageSetup = (PageSetup ?? PageSetup.ForPaper(PageSetup.PaperThermal80)).Normalized();
        Elements = (Elements ?? new List<RcptEl>())
            .Where(e => e is not null)
            .Take(200)
            .Select(e =>
            {
                e.Kind = PageSetup.NormalizeChoice(e.Kind,
                    PageSetup.ReceiptElementKinds, "Text");
                e.VariableKey = (e.VariableKey ?? string.Empty).Trim();
                if (e.Kind == "AutoText" && !RcptVars.IsKnown(e.VariableKey))
                    e.Kind = "Text";
                e.Text = (e.Text ?? string.Empty)[..Math.Min(2000, (e.Text ?? string.Empty).Length)];
                e.FontSize = double.IsFinite(e.FontSize) ? Math.Clamp(e.FontSize, 6, 36) : 11;
                return e;
            }).ToList();
        if (Elements.Count == 0)
            Elements = DefaultElements();
        ItemColumns = (ItemColumns ?? new List<RcptCol>())
            .Where(c => c is not null && ItemFieldKeys.Contains(c.FieldKey))
            .Take(13)
            .Select(c =>
            {
                c.Caption = string.IsNullOrWhiteSpace(c.Caption) ? c.FieldKey : c.Caption.Trim();
                c.Width = double.IsFinite(c.Width) && c.Width > 0 ? Math.Min(c.Width, 10) : 1;
                return c;
            }).ToList();
        if (ItemColumns.Count == 0)
            ItemColumns = DefaultItemColumns();
        TermsText = (TermsText ?? string.Empty).Trim();
        ExchangeReturnTerms = (ExchangeReturnTerms ?? string.Empty).Trim();
        return this;
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    public string ToJson() => JsonSerializer.Serialize(Normalized(), JsonOptions);

    /// <summary>Parses a receipt design; a legacy bare PageSetup
    /// payload (no Elements property) loads with default elements.
    /// Null when the payload is neither.</summary>
    public static RcptDes? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return null;
            if (!doc.RootElement.TryGetProperty(nameof(Elements), out _))
            {
                var setup = PageSetup.FromJson(json);
                return setup is null ? null : new RcptDes { PageSetup = setup }.Normalized();
            }
            return JsonSerializer.Deserialize<RcptDes>(json, JsonOptions)?.Normalized();
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>One variable in the receipt variables tree.</summary>
public sealed record RcptVar(string Class, string Key, string? CaptionKey = null)
{
    public string LangKey => CaptionKey ?? "PrnDes.Var" + Key;
}

/// <summary>
/// The receipt variable catalog shown in the designer's variables
/// tree (system / user / company / invoice classes). Every key
/// here resolves to a real value in InvPrn's receipt context —
/// a variable that cannot resolve is not listed.
/// </summary>
public static class RcptVars
{
    public static IReadOnlyList<string> Classes { get; } =
        new[] { "File", "Computer", "System", "User", "Company", "Customer", "Invoice" };

    public static IReadOnlyList<RcptVar> All { get; } = new[]
    {
        new RcptVar("File", "FileUser"),
        new RcptVar("Computer", "ComputerName"),
        new RcptVar("System", "PrintDate"),
        new RcptVar("System", "PrintTime"),
        new RcptVar("System", "PrinterName"),
        new RcptVar("System", "PageName"),
        new RcptVar("System", "PageNumber"),
        new RcptVar("System", "TotalPages"),
        new RcptVar("User", "CreatedBy"),
        new RcptVar("User", "Cashier"),
        new RcptVar("User", "SessionNo"),
        new RcptVar("Company", "CompanyName"),
        new RcptVar("Company", "CompanyContact"),
        new RcptVar("Company", "CompanyAddress"),
        new RcptVar("Company", "CompanyPhone"),
        new RcptVar("Company", "CompanyMobile"),
        new RcptVar("Company", "CompanyEmail"),
        new RcptVar("Company", "CompanyTaxNo"),
        new RcptVar("Company", "CompanyWebsite"),
        new RcptVar("Company", "CompanyLicense"),
        new RcptVar("Customer", "CustomerCode"),
        new RcptVar("Customer", "CustomerName"),
        new RcptVar("Customer", "CustomerAccount"),
        new RcptVar("Invoice", "ReceiptTitle"),
        new RcptVar("Invoice", "BillNo"),
        new RcptVar("Invoice", "ReferenceNo"),
        new RcptVar("Invoice", "InvoiceDate"),
        new RcptVar("Invoice", "InvoiceTime"),
        new RcptVar("Invoice", "PaymentMethod"),
        new RcptVar("Invoice", "PaymentDetails"),
        new RcptVar("Invoice", "Account"),
        new RcptVar("Invoice", "Customer"),
        new RcptVar("Invoice", "CustomerMobile"),
        new RcptVar("Invoice", "CostCenter"),
        new RcptVar("Invoice", "CreatedTime"),
        new RcptVar("Invoice", "DueDate"),
        new RcptVar("Invoice", "Statement"),
        new RcptVar("Invoice", "SalesRep"),
        new RcptVar("Invoice", "Warehouse"),
        new RcptVar("Invoice", "Currency"),
        new RcptVar("Invoice", "TotalQty"),
        new RcptVar("Invoice", "LineCount"),
        new RcptVar("Invoice", "LineDiscount"),
        new RcptVar("Invoice", "Additional"),
        new RcptVar("Invoice", "Rounding"),
        new RcptVar("Invoice", "InvoiceDiscount"),
        new RcptVar("Invoice", "SubTotal"),
        new RcptVar("Invoice", "TaxTotal"),
        new RcptVar("Invoice", "GrandTotal"),
        new RcptVar("Invoice", "AmountWords"),
        new RcptVar("Invoice", "Paid"),
        new RcptVar("Invoice", "Remaining"),
        new RcptVar("Invoice", "Change"),
        new RcptVar("Invoice", "Terms"),
        new RcptVar("Invoice", "ExchangeReturnTerms"),
        new RcptVar("Invoice", "Thanks")
    };

    public static bool IsKnown(string? key)
        => All.Any(v => string.Equals(v.Key, key, StringComparison.OrdinalIgnoreCase));

    public static string CanonicalKey(string? key)
        => All.FirstOrDefault(v =>
            string.Equals(v.Key, key, StringComparison.OrdinalIgnoreCase))?.Key ?? string.Empty;
}
