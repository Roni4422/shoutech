namespace ShouTech.Domain.Entities;

/// <summary>POS session lifecycle (migration 066).</summary>
public static class PosSessionStatuses
{
    public const string Open = "Open";
    public const string Closed = "Closed";
}

/// <summary>Tender types stored in pos_sale_tenders.tender_type. A sale
/// is settled by any combination of these; the on-account part is
/// the portion NOT collected at the till, which the document posting
/// leaves on the party ledger (step-4 settlement covers the rest).
/// Points are collected value paid from the customer's loyalty
/// balance (migration 136): the GL debit is Sales Discounts (305),
/// never drawer cash.</summary>
public static class PosTenderTypes
{
    public const string Cash = "Cash";
    public const string Card = "Card";
    public const string OnAccount = "OnAccount";
    public const string Points = "Points";
    public static readonly IReadOnlyList<string> All = new[] { Cash, Card, OnAccount, Points };
}

/// <summary>X/Z report kinds. X is a non-closing snapshot of an open
/// session; Z is the final close (the session is Closed and its
/// counted cash / variance are stored).</summary>
public static class PosReportKinds
{
    public const string X = "X";
    public const string Z = "Z";
}

/// <summary>The operations the POS task rail can offer (migration
/// 137). Only operations PosWin actually implements are listed;
/// unimplemented benchmark operations stay absent-with-reason in
/// docs/OPTWIN_SECTIONS.md instead of becoming dead buttons.</summary>
public static class PosTaskOperations
{
    public const string Products = "Products";
    public const string Session = "Session";
    public const string HoldBill = "HoldBill";
    public const string RecallHeld = "RecallHeld";
    public const string PosReturn = "PosReturn";
    public const string ClearSale = "ClearSale";
    public const string Checkout = "Checkout";
    public static readonly IReadOnlyList<string> All = new[]
        { Products, Session, HoldBill, RecallHeld, PosReturn, ClearSale, Checkout };
}

/// <summary>POS activity audit event kinds (migration 220): every
/// sensitive till action is recorded append-only with its before
/// and after values, so the history replays what changed, by whom,
/// on which terminal/session/cart — not only the posted result.</summary>
public static class PosActivityTypes
{
    public const string LineVoid = "LineVoid";
    public const string PriceChange = "PriceChange";
    public const string QuantityChange = "QuantityChange";
    public const string UnitChange = "UnitChange";
    public const string DiscountChange = "DiscountChange";
    public const string SaleCleared = "SaleCleared";
    public const string SalePosted = "SalePosted";
    public const string SessionOpened = "SessionOpened";
    public const string SessionClosed = "SessionClosed";
    public const string SessionReopened = "SessionReopened";
    public const string DrawerMovement = "DrawerMovement";
    /// <summary>Physical drawer kick (no-sale command or the
    /// automatic kick after a cash sale), recorded with its
    /// success/failure so an opened drawer is never invisible
    /// in the audit history. Free-text event_type: no migration.</summary>
    public const string DrawerOpened = "DrawerOpened";
    public static readonly IReadOnlyList<string> All = new[]
    {
        LineVoid, PriceChange, QuantityChange, UnitChange, DiscountChange,
        SaleCleared, SalePosted, SessionOpened, SessionClosed,
        SessionReopened, DrawerMovement, DrawerOpened
    };
}

/// <summary>One named tax in a POS cart breakdown: the tax's own
/// code/rate/mode with the taxable base and amount summed over
/// every cart line carrying it. Cashier screen, customer display
/// and receipt all render this same grouping, so the customer
/// never sees a single unnamed "Tax" lump (plan 11.23).</summary>
public sealed record PosTaxLine(
    string Code, decimal Rate, string CalculationMode,
    decimal Base, decimal Amount);

/// <summary>Groups cart tax amounts by tax identity
/// (code + rate + inclusive/exclusive mode). Lines without tax
/// (rate 0 and amount 0) never produce a phantom tax row; the
/// grouped amounts sum exactly to the cart tax total.</summary>
public static class PosTaxBreakdown
{
    public static IReadOnlyList<PosTaxLine> Group(
        IEnumerable<(string Code, decimal Rate, string Mode,
            decimal Base, decimal Amount)> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return lines
            .Where(l => l.Rate != 0m || l.Amount != 0m)
            .GroupBy(l => (Code: (l.Code ?? string.Empty).Trim(),
                l.Rate,
                Mode: string.IsNullOrWhiteSpace(l.Mode)
                    ? "Exclusive" : l.Mode.Trim()))
            .Select(g => new PosTaxLine(
                g.Key.Code, g.Key.Rate, g.Key.Mode,
                g.Sum(l => l.Base), g.Sum(l => l.Amount)))
            .OrderBy(l => l.Code, StringComparer.OrdinalIgnoreCase)
            .ThenBy(l => l.Rate)
            .ToList();
    }
}

/// <summary>One append-only POS activity audit row (migration 220).</summary>
public sealed class PosActivityEvent
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string? SessionId { get; set; }
    public string? SessionNo { get; set; }
    public string TerminalCode { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public string? CartKey { get; set; }
    public string? DocNo { get; set; }
    public string? ItemCode { get; set; }
    public string? ItemName { get; set; }
    public string? BeforeValue { get; set; }
    public string? AfterValue { get; set; }
    public decimal? TotalBefore { get; set; }
    public decimal? TotalAfter { get; set; }
    public string? Reason { get; set; }
    public string AtUtc { get; set; } = string.Empty;
}

/// <summary>Held-bill lifecycle (migration 066).</summary>
public static class PosHeldStatuses
{
    public const string Held = "Held";
    public const string Recalled = "Recalled";
    public const string Cancelled = "Cancelled";
}

/// <summary>One POS session: a cashier's shift on one terminal, from the
/// opening cash count to the counted close (migration 066). Expected /
/// variance are written at close from real session data:
/// expected = opening + SUM(Cash tenders of the session) — refund rows
/// are negative, so returns reduce the expectation automatically.</summary>
public sealed class PosSession
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string SessionNo { get; set; } = string.Empty;
    public string TerminalCode { get; set; } = string.Empty;
    public string Cashier { get; set; } = string.Empty;
    public int? WarehouseId { get; set; }
    public string CurrencyCode { get; set; } = "";
    public decimal OpeningCash { get; set; }
    public string Status { get; set; } = PosSessionStatuses.Open;
    public string? OpenedAt { get; set; }
    public string? OpenedBy { get; set; }
    public string? ClosedAt { get; set; }
    public string? ClosedBy { get; set; }
    public decimal? CountedCash { get; set; }
    public decimal? ExpectedCash { get; set; }
    public decimal? Variance { get; set; }
    public string? Notes { get; set; }
    /// <summary>Journal document number of the shift-close GL entry
    /// (migration 185, source PCL); null while open, after a reopen,
    /// and on a close that needed no entry (zero variance and no
    /// closing-account transfer).</summary>
    public string? JournalRef { get; set; }
    public string DisplayName => $"{SessionNo} — {TerminalCode} ({Status})";
}

/// <summary>One tender applied to one POS document. Amount is the part
/// of the bill this tender settles (always positive on a sale; refund
/// rows written by a return carry a NEGATIVE amount). For cash,
/// TenderedAmount is what the customer handed over and ChangeAmount
/// the over-tender returned — change never settles the bill.</summary>
public sealed class PosTender
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? SessionId { get; set; }
    public long DocId { get; set; }
    public string DocNo { get; set; } = string.Empty;
    public string DocKind { get; set; } = "POS";
    public string TenderType { get; set; } = PosTenderTypes.Cash;
    public decimal Amount { get; set; }
    public decimal? TenderedAmount { get; set; }
    public decimal ChangeAmount { get; set; }
    public string? CardRef { get; set; }
    /// <summary>The payment method chosen at the till (migration
    /// 136, L7): payment_methods.code. Null on legacy tenders written
    /// before method tenders existed; posting falls back to the
    /// tender-type GL account for those rows only.</summary>
    public string? PaymentMethodCode { get; set; }
    /// <summary>The GL account this tender settles through, stamped
    /// by posting from the payment method (or the tender-type
    /// fallback) so a later method edit never rewrites history.</summary>
    public string? GlAccountCode { get; set; }
    /// <summary>Card commission for this tender (migration 136):
    /// positive expense on a sale, negative reversal on a return.
    /// The settlement GL leg is net of commission; the commission
    /// leg debits (sale) / credits (return) the method's commission
    /// account.</summary>
    public decimal CommissionAmount { get; set; }
    /// <summary>Loyalty points moved by a Points tender (migration
    /// 136): positive redeemed on a sale, negative restored on a
    /// return. Points are currency-valued units (1 point settles 1
    /// currency unit), so this equals Amount for Points tenders.</summary>
    public decimal PointsAmount { get; set; }
}

/// <summary>One line of a parked bill (migration 066).</summary>
public sealed class PosHeldLine
{
    public int LineNo { get; set; }
    public long? ItemId { get; set; }
    public string? ItemCode { get; set; }
    public string Description { get; set; } = string.Empty;
    public string? Unit { get; set; }
    public decimal Qty { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal DiscountPct { get; set; }
    public decimal TaxRate { get; set; }
    public int? WarehouseId { get; set; }
    public decimal LineSubtotal => decimal.Round(Qty * UnitPrice * (1m - DiscountPct / 100m), 4, MidpointRounding.AwayFromZero);
    public decimal LineTax => decimal.Round(LineSubtotal * TaxRate / 100m, 4, MidpointRounding.AwayFromZero);
    public decimal LineTotal => LineSubtotal + LineTax;
}

/// <summary>A parked (held) bill: persisted in the database with its
/// lines, its customer and its bill discount, so it survives the till
/// closing and recalls with identical lines and totals.</summary>
public sealed class PosHeldBill
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? SessionId { get; set; }
    public string HeldNo { get; set; } = string.Empty;
    public string Cashier { get; set; } = string.Empty;
    public long? PartyId { get; set; }
    public string? PartyCode { get; set; }
    public string? PartyName { get; set; }
    public string CurrencyCode { get; set; } = "";
    public decimal BillDiscount { get; set; }
    public string? Notes { get; set; }
    public string Status { get; set; } = PosHeldStatuses.Held;
    public string? CreatedAt { get; set; }
    public List<PosHeldLine> Lines { get; set; } = new();
    public decimal Subtotal => Lines.Sum(l => l.LineSubtotal);
    public decimal TaxAmount => Lines.Sum(l => l.LineTax);
    /// <summary>The bill total exactly as the till computes it: lines
    /// minus the bill discount plus tax (the InvDoc shape).</summary>
    public decimal GrandTotal => decimal.Round(Subtotal - BillDiscount + TaxAmount, 4, MidpointRounding.AwayFromZero);
}

/// <summary>Per-company POS settings (migrations 066 + 136).
/// Session-less selling is possible ONLY when AllowSessionless is
/// explicitly set — and even then the caller must hold
/// POS.SESSION.BYPASS. The L4 behaviours govern real consumers:
/// HeldBillsLimit caps HoldBillAsync, ReturnsWindowDays gates the
/// POS return flow (0 = no limit), AutoPrintReceipt gates receipt
/// printing after a posted sale, and the receipt width / margins /
/// header / footer shape InvPrn's receipt page. The L5 loyalty
/// rates drive earn/redeem at POS checkout through posting;
/// loyalty defaults OFF (Phenix accumulate-points unchecked) and
/// the rates stay 0 until configured.</summary>
public sealed class PosSettings
{
    public bool AllowSessionless { get; set; }
    public string? DefaultTerminalCode { get; set; }
    public int? DefaultWarehouseId { get; set; }
    public int HeldBillsLimit { get; set; } = 3;
    public int ReturnsWindowDays { get; set; }
    public bool AutoPrintReceipt { get; set; } = true;
    public int ReceiptWidthMm { get; set; } = 80;
    public int ReceiptMarginRightMm { get; set; } = 5;
    public int ReceiptMarginLeftMm { get; set; } = 5;
    public int ReceiptMarginTopMm { get; set; }
    public string? ReceiptHeaderText { get; set; }
    public string? ReceiptFooterText { get; set; }
    public bool LoyaltyEnabled { get; set; }
    public decimal LoyaltyEarnPct { get; set; }
    public decimal LoyaltyRedeemPct { get; set; }
    public decimal LoyaltyMinPoints { get; set; }
}

/// <summary>One POS-enabled payment method as the till sees it
/// (migration 136, L7): a payment_methods row resolved for the
/// company (company rows override the global defaults by code).
/// Kind maps to a tender type: Cash → Cash; Card / BankTransfer /
/// Cheque → Card (collected non-cash); Other with code CREDIT →
/// OnAccount (the on-account method); any other Other method is a
/// collected tender settled through its GL account.</summary>
public sealed class PosPaymentMethod
{
    public string Code { get; set; } = string.Empty;
    public string NameEn { get; set; } = string.Empty;
    public string? NameAr { get; set; }
    public string Kind { get; set; } = "Cash";
    public string? GlAccountCode { get; set; }
    public string? SettlementBankCode { get; set; }
    public decimal CommissionPct { get; set; }
    /// <summary>Fixed commission charged per payment (migration
    /// 189), added to the percentage part — the payment-methods
    /// definition carries both fields.</summary>
    public decimal CommissionFixed { get; set; }
    public decimal CommissionCap { get; set; }
    public string? CommissionAccountCode { get; set; }
    public bool RequiresReference { get; set; }
    public string? Shortcut { get; set; }
    public int SortOrder { get; set; }
    public string TenderType => PosPaymentMethodMath.TenderTypeFor(this);
    public string DisplayName => string.IsNullOrWhiteSpace(NameEn) ? Code : NameEn;
    public string DisplayNameFor(string? languageCode)
        => languageCode is not null && languageCode.StartsWith("ar", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(NameAr) ? NameAr! : DisplayName;
}

/// <summary>Pure payment-method mapping / commission math (L7) — no
/// I/O, so the till, posting and the tests can never disagree.</summary>
public static class PosPaymentMethodMath
{
    public const string CreditCode = "CREDIT";

    public static string TenderTypeFor(PosPaymentMethod method)
    {
        ArgumentNullException.ThrowIfNull(method);
        return TenderTypeFor(method.Code, method.Kind);
    }

    public static string TenderTypeFor(string? code, string? kind)
    {
        if (string.Equals(code?.Trim(), CreditCode, StringComparison.OrdinalIgnoreCase))
            return PosTenderTypes.OnAccount;
        return (kind ?? string.Empty).Trim() switch
        {
            "Cash" => PosTenderTypes.Cash,
            _ => PosTenderTypes.Card
        };
    }

    /// <summary>Commission for one tender amount: the fixed amount
    /// plus pct of the amount (owner 2026-12-17, e.g. Visa 2.5%),
    /// capped by CommissionCap when a cap is configured (&gt; 0).
    /// A zero tender charges nothing; a return tender reverses the
    /// same total with the opposite sign. This is THE commission
    /// formula — POS checkout, split payment and posting all call it
    /// so the till and the GL can never disagree.</summary>
    public static decimal CommissionFor(PosPaymentMethod method, decimal amount)
        => CommissionFor(method, amount, 2);

    /// <summary>Commission rounded to the tender currency's minor
    /// unit (KWD/BHD/OMR/JOD carry 3 decimals: 2.5% of 50.000 is
    /// exactly 1.250, so the bank leg is 48.750 — never 48.75
    /// rounded at 2 decimals and never a fils lost).</summary>
    public static decimal CommissionFor(PosPaymentMethod method, decimal amount, int decimals)
    {
        ArgumentNullException.ThrowIfNull(method);
        if ((method.CommissionPct <= 0m && method.CommissionFixed <= 0m) || amount == 0m) return 0m;
        var commission = PosTenderMath.Round(
            Math.Max(0m, method.CommissionFixed)
            + Math.Abs(amount) * Math.Max(0m, method.CommissionPct) / 100m, decimals);
        if (method.CommissionCap > 0m)
            commission = Math.Min(commission, PosTenderMath.Round(method.CommissionCap, decimals));
        return amount < 0m ? -commission : commission;
    }
}

/// <summary>One configured POS task-rail entry for a terminal
/// (migration 137, L6): which operation, its shortcut, group,
/// colour, order and visibility. PosWin builds its rail from these
/// rows; defaults equal the pre-137 rail and seed on first read.</summary>
public sealed class PosTerminalTask
{
    public string TerminalCode { get; set; } = string.Empty;
    public string OperationKey { get; set; } = string.Empty;
    public string? Shortcut { get; set; }
    public string? GroupKey { get; set; }
    public string? Colour { get; set; }
    public int SortOrder { get; set; }
    public bool IsVisible { get; set; } = true;
}

/// <summary>Per-terminal touch-surface settings (migration 137,
/// L6): the product-button size and whether product buttons show
/// images / stock. Consumed by PosWin's product strip.</summary>
public sealed class PosTerminalTouch
{
    public string TerminalCode { get; set; } = string.Empty;
    public int ProductButtonWidth { get; set; } = 140;
    public int ProductButtonHeight { get; set; } = 96;
    public bool ShowProductImages { get; set; } = true;
    public bool ShowProductStock { get; set; } = true;
    /// <summary>Touch product strip enabled at this point
    /// (migration 191); off = scan/keyboard selling only.</summary>
    public bool TouchEnabled { get; set; } = true;
    /// <summary>Group headings over the touch strip items.</summary>
    public bool ShowItemGroups { get; set; }
    /// <summary>POS-fields visibility (migration 191).</summary>
    public bool ShowCustomerField { get; set; } = true;
    public bool ShowRepField { get; set; } = true;
    public bool ShowDiscountField { get; set; } = true;
}

/// <summary>One denomination row of a cash count (migration 138):
/// quantity × denomination value. The counted cash of a close is
/// the sum of its rows — never a typed total.</summary>
public sealed class PosCashDenomination
{
    public decimal DenominationValue { get; set; }
    public int Quantity { get; set; }
    public decimal Amount => PosTenderMath.Round(DenominationValue * Quantity);
}

/// <summary>One payment-method total on an X/Z report.</summary>
public sealed class PosMethodTotal
{
    public string PaymentMethodCode { get; set; } = string.Empty;
    public string TenderType { get; set; } = string.Empty;
    public decimal SalesAmount { get; set; }
    public decimal RefundAmount { get; set; }
    public decimal CommissionAmount { get; set; }
    public decimal NetAmount => SalesAmount - RefundAmount;
}

/// <summary>Pure denomination-count math (migration 138).</summary>
public static class PosCashCountMath
{
    /// <summary>Editable starting denominations for a count sheet;
    /// the cashier edits values/quantities per currency. A previous
    /// close's denominations replace this template when present.</summary>
    public static readonly IReadOnlyList<decimal> DefaultDenominations =
        new[] { 1000m, 500m, 200m, 100m, 50m, 20m, 10m, 5m, 1m, 0.5m, 0.25m, 0.1m, 0.05m, 0.01m };

    public static decimal Total(IEnumerable<PosCashDenomination> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return PosTenderMath.Round(rows.Sum(r => r.Amount));
    }

    public static void Validate(IEnumerable<PosCashDenomination> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var seen = new HashSet<decimal>();
        foreach (var row in rows)
        {
            if (row.DenominationValue <= 0m)
                throw new AppError(ErrorCodes.PosDenominationInvalid, "A denomination value must be positive.");
            if (row.Quantity < 0)
                throw new AppError(ErrorCodes.PosDenominationInvalid, "A denomination quantity cannot be negative.");
            if (!seen.Add(PosTenderMath.Round(row.DenominationValue)))
                throw new AppError(ErrorCodes.PosDenominationInvalid, "Each denomination value may appear once in a count.");
        }
    }
}

/// <summary>Pure loyalty earn/redeem math (L5). Points are
/// currency-valued units: earning credits Round(total × earn%),
/// redeeming settles up to min(balance, Round(total × redeem%))
/// and only once the balance reaches the configured minimum.</summary>
public static class PosLoyaltyMath
{
    public static decimal EarnFor(decimal billTotal, PosSettings settings, int decimals = 2)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.LoyaltyEnabled || billTotal <= 0m || settings.LoyaltyEarnPct <= 0m) return 0m;
        return PosTenderMath.Round(billTotal * settings.LoyaltyEarnPct / 100m, decimals);
    }

    public static decimal MaxRedeemable(decimal billTotal, decimal balance, PosSettings settings, int decimals = 2)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.LoyaltyEnabled || billTotal <= 0m || balance <= 0m) return 0m;
        if (balance < settings.LoyaltyMinPoints) return 0m;
        var cap = PosTenderMath.Round(billTotal * settings.LoyaltyRedeemPct / 100m, decimals);
        return Math.Min(PosTenderMath.Round(balance, decimals), cap);
    }

    public static void ValidateRedeem(decimal points, decimal billTotal, decimal balance, PosSettings settings, int decimals = 2)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (points <= 0m) return;
        if (!settings.LoyaltyEnabled)
            throw new AppError(ErrorCodes.PosLoyaltyInvalid, "Loyalty points cannot be redeemed while loyalty is disabled for this company.");
        if (balance < settings.LoyaltyMinPoints)
            throw new AppError(ErrorCodes.PosLoyaltyInvalid,
                $"The loyalty balance {PosTenderMath.Round(balance, decimals)} has not reached the minimum {settings.LoyaltyMinPoints} points required to redeem.");
        var max = MaxRedeemable(billTotal, balance, settings, decimals);
        if (PosTenderMath.Round(points, decimals) > max)
            throw new AppError(ErrorCodes.PosLoyaltyInvalid,
                $"Points redeemed {PosTenderMath.Round(points, decimals)} exceed the redeemable maximum {max} for this bill.");
    }
}

/// <summary>One product row for the POS touch grid / search: the
/// item's own data (code, names, sale price, default unit, tax,
/// image path where the item card carries one).</summary>
public sealed class PosProduct
{
    public long ItemId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public string Unit { get; set; } = string.Empty;
    public decimal TaxRate { get; set; }
    public string? ImagePath { get; set; }
    public bool HasBatch { get; set; }
    public bool HasSerial { get; set; }
    /// <summary>Service / non-stock item (is_service): sellable
    /// at the till, never stock. Drives the POS service screen.</summary>
    public bool IsService { get; set; }
    /// <summary>Items group code for touch-strip grouping.</summary>
    public string? GroupCode { get; set; }
    public decimal OnHandQty { get; set; }
    public decimal ReservedQty { get; set; }
    public decimal SellableQty => Math.Max(0m, OnHandQty - ReservedQty);
}

/// <summary>One line of the original bill as a POS return sees it: what
/// was sold, what has already been returned by earlier POS returns,
/// and what remains returnable.</summary>
public sealed record PosReturnableLine(
    int LineNo, long? ItemId, string ItemCode, string Description,
    string? Unit, decimal QtySold, decimal UnitPrice, decimal DiscountPct,
    decimal TaxRate, int? WarehouseId, decimal QtyAlreadyReturned)
{
    public decimal QtyReturnable => QtySold - QtyAlreadyReturned;
    public string TaxCalculationMode { get; init; } = "Exclusive";
    public string TaxCode { get; init; } = string.Empty;
}

/// <summary>The original posted POS bill a return is taken against.</summary>
public sealed class PosOriginalBill
{
    public long DocId { get; set; }
    public string DocNo { get; set; } = string.Empty;
    public string DocDate { get; set; } = string.Empty;
    public long? PartyId { get; set; }
    public string? PartyCode { get; set; }
    public string? PartyName { get; set; }
    public string CurrencyCode { get; set; } = "";
    public decimal ExchangeRate { get; set; } = 1m;
    public decimal DiscountAmount { get; set; }
    public decimal ExtraAmount { get; set; }
    public decimal GrandTotal { get; set; }
    public decimal PaidAmount { get; set; }
    public Guid? SessionId { get; set; }
    public string TaxProgramCode { get; set; } = string.Empty;
    public List<PosReturnableLine> Lines { get; set; } = new();
    /// <summary>Lines subtotal of the ORIGINAL bill (for pro-rata
    /// header discount/extra allocation to a partial return).</summary>
    public decimal LinesSubtotal => Lines.Sum(line =>
    {
        var gross = line.QtySold * line.UnitPrice;
        var discounted = decimal.Round(
            gross - gross * (line.DiscountPct / 100m),
            4,
            MidpointRounding.AwayFromZero);
        if (line.TaxRate <= 0m ||
            !string.Equals(line.TaxCalculationMode, "Inclusive", StringComparison.OrdinalIgnoreCase))
            return discounted;
        return decimal.Round(
            discounted / (1m + line.TaxRate / 100m),
            4,
            MidpointRounding.AwayFromZero);
    });
}

/// <summary>Drawer movement kinds (migration 150): OUT is a paid-out
/// (money leaves the drawer), IN is a paid-in (float top-up / cash
/// added to the drawer during the session).</summary>
public static class PosDrawerMovementKinds
{
    public const string In = "IN";
    public const string Out = "OUT";
    public static bool IsValid(string? kind) => kind is In or Out;
}

/// <summary>One drawer movement recorded against an open session
/// (paid-out migration 104; paid-in migration 150): money that left
/// (OUT) or entered (IN) the drawer — it is NOT a tender; it posts
/// its own drawer GL (migration 180) and OUT subtracts from / IN
/// adds to the session's expected cash in the Z report and at
/// close, where the over/short variance (and any counted-cash
/// transfer to the terminal closing account) journals as PCL.</summary>
public sealed class PosSessionExpense
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SessionId { get; set; }
    public string ExpenseNo { get; set; } = string.Empty;
    public string MovementKind { get; set; } = PosDrawerMovementKinds.Out;
    public decimal Amount { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string? ReferenceNo { get; set; }
    public string? CreatedBy { get; set; }
    public string? CreatedAt { get; set; }
    /// <summary>Journal document number of the GL entry this
    /// movement posted (migration 180); null on pre-180 rows.</summary>
    public string? JournalRef { get; set; }
}

/// <summary>Subject kinds a numeric POS discount limit binds to
/// (migration 104, pos_discount_limits).</summary>
public static class PosDiscountLimitSubjects
{
    public const string User = "USER";
    public const string Role = "ROLE";
}

/// <summary>One per-terminal / per-cashier performance row over a
/// period (sales cycle W9): posted POS sales and POS returns of the
/// sessions the cashier ran on the terminal, the discounts given on
/// those sales, the paid-outs taken from those sessions' drawers,
/// and the average basket (gross sales / sales count).</summary>
public sealed class PosPerformanceRow
{
    public string TerminalCode { get; set; } = string.Empty;
    public string Cashier { get; set; } = string.Empty;
    public int SalesCount { get; set; }
    public decimal GrossSales { get; set; }
    public int ReturnsCount { get; set; }
    public decimal ReturnsTotal { get; set; }
    public decimal DiscountsGiven { get; set; }
    public decimal PaidOuts { get; set; }
    public decimal PaidIns { get; set; }
    public decimal NetSales => GrossSales - ReturnsTotal;
    public decimal AverageBasket => SalesCount == 0 ? 0m : decimal.Round(GrossSales / SalesCount, 2, MidpointRounding.AwayFromZero);
}

/// <summary>Z-report data for one session (real session rows only):
/// sales/returns counts and totals, tenders by type, tax, and the
/// drawer expectation against the counted close.</summary>
public sealed class PosZReport
{
    /// <summary>X for an open-session snapshot, Z for the final
    /// close (migration 138).</summary>
    public string ReportKind { get; set; } = PosReportKinds.X;
    public Guid SessionId { get; set; }
    public string SessionNo { get; set; } = string.Empty;
    public string TerminalCode { get; set; } = string.Empty;
    public string Cashier { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public decimal OpeningCash { get; set; }
    public int SalesCount { get; set; }
    public decimal SalesTotal { get; set; }
    public int ReturnsCount { get; set; }
    public decimal ReturnsTotal { get; set; }
    public decimal DiscountTotal { get; set; }
    public decimal TaxTotal { get; set; }
    public decimal CashTendered { get; set; }
    public decimal CardTendered { get; set; }
    public decimal OnAccountTendered { get; set; }
    public decimal CashRefunded { get; set; }
    public decimal CardRefunded { get; set; }
    public decimal PointsTendered { get; set; }
    public decimal PointsRefunded { get; set; }
    public decimal LoyaltyEarned { get; set; }
    public decimal LoyaltyRedeemed { get; set; }
    public decimal CommissionTotal { get; set; }
    public List<PosMethodTotal> MethodTotals { get; set; } = new();
    public List<PosCashDenomination> Denominations { get; set; } = new();
    /// <summary>Cash paid out of the drawer during the session
    /// (migration 104) — counts and total; the total is subtracted
    /// from the drawer expectation.</summary>
    public int PaidOutsCount { get; set; }
    public decimal PaidOutsTotal { get; set; }
    /// <summary>Cash paid into the drawer during the session
    /// (migration 150) — counts and total; the total is added to
    /// the drawer expectation.</summary>
    public int PaidInsCount { get; set; }
    public decimal PaidInsTotal { get; set; }
    /// <summary>opening + cash sales − cash refunds − paid-outs + paid-ins.</summary>
    public decimal ExpectedCash { get; set; }
    public decimal? CountedCash { get; set; }
    public decimal? Variance { get; set; }
    /// <summary>Shift-close GL journal document number (PCL,
    /// migration 185); null on X reports and on closes that needed
    /// no entry.</summary>
    public string? JournalRef { get; set; }
    /// <summary>Terminal cashbox-closing account the counted cash
    /// closed to, when the terminal defines one.</summary>
    public string? ClosingAccountCode { get; set; }
    public decimal NetSales => SalesTotal - ReturnsTotal;
}

/// <summary>
/// Pure POS tender / drawer math — no I/O, so the Kern.Tests facts, the
/// repository and the windows can never disagree.
///
/// Sale rule: the APPLIED amounts (cash applied + card + on-account)
/// must equal the bill total exactly. Cash may be tendered above its
/// applied part; the excess is change and settles nothing. On-account
/// requires a named party (a walk-in has no ledger to owe on).
/// </summary>
public static class PosTenderMath
{
    public static decimal Round(decimal value) => Round(value, 2);

    public static decimal Round(decimal value, int decimals)
        => decimal.Round(value, Math.Clamp(decimals, 0, 4), MidpointRounding.AwayFromZero);

    /// <summary>Minor-unit decimals of a tender currency: the Gulf
    /// dinar/rial currencies (KWD, BHD, OMR, JOD) carry 3 (fils),
    /// everything else the usual 2. Split allocation, commission and
    /// exact-total validation all round at this precision so a
    /// 100.125 KWD bill settles exactly instead of failing a
    /// 2-decimal comparison.</summary>
    public static int DecimalsForCurrency(string? currencyCode)
        => (currencyCode ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            "KWD" or "BHD" or "OMR" or "JOD" => 3,
            _ => 2
        };

    /// <summary>Validates a sale's tenders against its bill total and
    /// returns the cash change due. Throws AppError POS-1004/POS-1005.
    /// <paramref name="exchangeCredit"/> (W9 exchanges) is the part of
    /// an on-account tender that is NOT party credit at all: it is a
    /// return credit consumed by this sale, whose offsetting credit
    /// leg the exchange's return document posts — so it is allowed
    /// for a walk-in up to that amount; any on-account beyond it
    /// still requires a named party.</summary>
    public static decimal ValidateSaleTenders(decimal billTotal, IReadOnlyList<PosTender> tenders, bool hasParty, decimal exchangeCredit = 0m, int decimals = 2)
    {
        if (billTotal < 0) throw new AppError(ErrorCodes.PosTenderInvalid, "A bill total cannot be negative.");
        if (exchangeCredit < 0) throw new AppError(ErrorCodes.PosTenderInvalid, "An exchange credit cannot be negative.");
        ArgumentNullException.ThrowIfNull(tenders);
        var applied = 0m;
        var change = 0m;
        foreach (var t in tenders)
        {
            if (!PosTenderTypes.All.Contains(t.TenderType))
                throw new AppError(ErrorCodes.PosTenderInvalid, $"Unknown tender type '{t.TenderType}'.", t.TenderType);
            if (t.Amount < 0)
                throw new AppError(ErrorCodes.PosTenderInvalid, "A sale tender amount cannot be negative.");
            applied += t.Amount;
            if (t.TenderType == PosTenderTypes.OnAccount && t.Amount > Round(exchangeCredit, decimals) && !hasParty)
                throw new AppError(ErrorCodes.PosTenderInvalid,
                    "An on-account tender requires a named customer; a walk-in sale cannot be put on account.");
            if (t.TenderType == PosTenderTypes.Points && t.Amount > 0 && !hasParty)
                throw new AppError(ErrorCodes.PosTenderInvalid,
                    "A points tender requires a named customer; a walk-in has no loyalty balance to redeem.");
            if (t.TenderType == PosTenderTypes.Points && t.TenderedAmount is decimal pointsTendered && Round(pointsTendered, decimals) != Round(t.Amount, decimals))
                throw new AppError(ErrorCodes.PosTenderInvalid,
                    "A points tender redeems its exact amount; it cannot over-tender.");
            if (t.TenderType == PosTenderTypes.Cash)
            {
                var tendered = t.TenderedAmount ?? t.Amount;
                if (tendered < t.Amount)
                    throw new AppError(ErrorCodes.PosTenderInvalid,
                        "The cash handed over cannot be less than the cash amount applied to the bill.");
                change += tendered - t.Amount;
                if (t.ChangeAmount != 0m && Round(t.ChangeAmount, decimals) != Round(tendered - t.Amount, decimals))
                    throw new AppError(ErrorCodes.PosTenderInvalid,
                        "The recorded change does not equal the cash over-tender.");
            }
            if (t.TenderType == PosTenderTypes.Card && t.TenderedAmount is decimal cardTendered && cardTendered != t.Amount)
                throw new AppError(ErrorCodes.PosTenderInvalid,
                    "A card tender is authorised for its exact amount; it cannot over-tender.");
        }
        if (Round(applied, decimals) != Round(billTotal, decimals))
            throw new AppError(ErrorCodes.PosTenderMismatch,
                $"Tenders settle {Round(applied, decimals)} but the bill total is {Round(billTotal, decimals)}; the applied tenders must equal the bill exactly (over-tendered cash is change, not settlement).");
        return Round(change, decimals);
    }

    /// <summary>The amount of a sale that was actually collected at the
    /// till (cash applied + card + redeemed points) — the document's
    /// paid_amount, whose party-ledger settlement step 4 already
    /// posts. Points are collected value (the GL debit is Sales
    /// Discounts, not cash); the on-account remainder stays as the
    /// party's balance.</summary>
    public static decimal CollectedAmount(IReadOnlyList<PosTender> tenders)
        => tenders.Where(t => t.TenderType is PosTenderTypes.Cash or PosTenderTypes.Card or PosTenderTypes.Points).Sum(t => t.Amount);

    public static decimal OnAccountAmount(IReadOnlyList<PosTender> tenders)
        => tenders.Where(t => t.TenderType == PosTenderTypes.OnAccount).Sum(t => t.Amount);

    public static decimal CashApplied(IReadOnlyList<PosTender> tenders)
        => tenders.Where(t => t.TenderType == PosTenderTypes.Cash).Sum(t => t.Amount);

    public static decimal CardApplied(IReadOnlyList<PosTender> tenders)
        => tenders.Where(t => t.TenderType == PosTenderTypes.Card).Sum(t => t.Amount);

    public static decimal PointsApplied(IReadOnlyList<PosTender> tenders)
        => tenders.Where(t => t.TenderType == PosTenderTypes.Points).Sum(t => t.Amount);

    /// <summary>Expected drawer cash: opening float + cash applied on
    /// sales − cash refunded on returns (refund tender rows are stored
    /// negative, so this is opening + SUM(cash amounts)).</summary>
    public static decimal ExpectedCash(decimal openingCash, IEnumerable<PosTender> sessionTenders)
        => openingCash + sessionTenders.Where(t => t.TenderType == PosTenderTypes.Cash).Sum(t => t.Amount);

    /// <summary>Expected drawer cash with paid-outs (migration 104):
    /// every recorded session expense left the drawer, so it reduces
    /// the expectation exactly like a cash refund does.</summary>
    public static decimal ExpectedCash(decimal openingCash, IEnumerable<PosTender> sessionTenders, decimal paidOutsTotal)
        => ExpectedCash(openingCash, sessionTenders) - paidOutsTotal;

    /// <summary>Expected drawer cash with both drawer movements
    /// (migration 150): paid-outs leave, paid-ins enter.</summary>
    public static decimal ExpectedCash(decimal openingCash, IEnumerable<PosTender> sessionTenders, decimal paidOutsTotal, decimal paidInsTotal)
        => ExpectedCash(openingCash, sessionTenders, paidOutsTotal) + paidInsTotal;

    /// <summary>The net a POS exchange settles: positive when the new
    /// sale is worth more than the return (the customer pays the
    /// difference), negative when the return is worth more (the
    /// customer is refunded the difference), zero when they match
    /// (no money moves; the return credit covers the sale exactly).</summary>
    public static decimal ExchangeNet(decimal newSaleTotal, decimal returnTotal)
        => Round(newSaleTotal) - Round(returnTotal);

    /// <summary>Validates return quantities against the original bill:
    /// every returned line must exist on the original and the quantity
    /// (in the original line's unit, the only unit a return is taken
    /// in) must not exceed what remains returnable. POS-1006.</summary>
    public static void ValidateReturnQuantities(PosOriginalBill original, IReadOnlyDictionary<int, decimal> qtyByLineNo)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(qtyByLineNo);
        foreach (var (lineNo, qty) in qtyByLineNo)
        {
            if (qty <= 0) continue;
            var line = original.Lines.FirstOrDefault(l => l.LineNo == lineNo)
                ?? throw new AppError(ErrorCodes.PosReturnOriginalInvalid,
                    $"Line {lineNo} is not on the original bill '{original.DocNo}'.", original.DocNo);
            if (qty > line.QtyReturnable)
                throw new AppError(ErrorCodes.PosReturnExceedsSold,
                    $"Cannot return {qty} of '{line.Description}': {line.QtySold} sold, {line.QtyAlreadyReturned} already returned.", line.ItemCode);
        }
    }

    /// <summary>Pro-rata share of an original header amount (discount /
    /// extra / paid) belonging to a partial return whose lines subtotal
    /// is <paramref name="returnedLinesSubtotal"/> of the original's
    /// <paramref name="originalLinesSubtotal"/> — the step-5 symmetric
    /// allocation, so original + return stored totals net exactly.</summary>
    public static decimal ProRata(decimal headerAmount, decimal returnedLinesSubtotal, decimal originalLinesSubtotal)
    {
        if (originalLinesSubtotal == 0m) return 0m;
        return decimal.Round(headerAmount * returnedLinesSubtotal / originalLinesSubtotal, 4, MidpointRounding.AwayFromZero);
    }
}


/// <summary>
/// Pure split-payment allocation for the POS payment window (the
/// Total button): the cashier types an amount, presses a payment
/// method (cash / K-Net / Visa / credit / any configured method) and
/// that amount is allocated to the method; pressing a method with no
/// typed amount allocates the whole remainder. Allocated + remaining
/// always equals the bill total at the currency's minor unit (KWD 3
/// decimals); over-allocation is refused, under-allocation cannot
/// complete (IsBalanced gates OK), and a credit (on-account)
/// allocation requires a named customer. No I/O: the window, posting
/// validation (PosTenderMath.ValidateSaleTenders) and the tests share
/// this one rule set.
/// </summary>
public sealed class PosSplitAllocator
{
    private readonly List<(PosPaymentMethod Method, decimal Amount, string? CardRef)> _allocations = new();

    public PosSplitAllocator(decimal billTotal, int decimals, bool hasParty)
    {
        if (billTotal < 0) throw new AppError(ErrorCodes.PosTenderInvalid, "A bill total cannot be negative.");
        Decimals = Math.Clamp(decimals, 0, 4);
        BillTotal = PosTenderMath.Round(billTotal, Decimals);
        HasParty = hasParty;
    }

    public decimal BillTotal { get; }
    public int Decimals { get; }
    public bool HasParty { get; }
    public IReadOnlyList<(PosPaymentMethod Method, decimal Amount, string? CardRef)> Allocations => _allocations;
    public decimal Allocated => PosTenderMath.Round(_allocations.Sum(a => a.Amount), Decimals);
    public decimal Remaining => PosTenderMath.Round(BillTotal - Allocated, Decimals);
    public bool IsBalanced => Remaining == 0m;

    public decimal AmountFor(string methodCode)
        => _allocations.Where(a => string.Equals(a.Method.Code, methodCode, StringComparison.OrdinalIgnoreCase))
            .Sum(a => a.Amount);

    /// <summary>Allocates <paramref name="typedAmount"/> to the method
    /// (accumulating onto an earlier allocation to the same method);
    /// a typed amount of zero allocates the whole remainder. Returns
    /// the amount allocated by this press.</summary>
    public decimal Allocate(PosPaymentMethod method, decimal typedAmount, string? cardRef = null)
    {
        ArgumentNullException.ThrowIfNull(method);
        if (method.TenderType == PosTenderTypes.OnAccount && !HasParty)
            throw new AppError(ErrorCodes.PosTenderInvalid,
                "A credit (on-account) allocation requires a named customer; a walk-in sale cannot be put on account.");
        if (typedAmount < 0)
            throw new AppError(ErrorCodes.PosTenderInvalid, "An allocated amount cannot be negative.");
        var amount = typedAmount == 0m ? Remaining : PosTenderMath.Round(typedAmount, Decimals);
        if (amount <= 0m)
            throw new AppError(ErrorCodes.PosTenderMismatch,
                "The bill is already fully allocated; clear an allocation before allocating more.");
        if (amount > Remaining)
            throw new AppError(ErrorCodes.PosTenderMismatch,
                $"Allocating {amount} to {method.Code} exceeds the remaining {Remaining} of the {BillTotal} bill; split allocations must equal the bill exactly.");
        var index = _allocations.FindIndex(a =>
            string.Equals(a.Method.Code, method.Code, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
        {
            var existing = _allocations[index];
            _allocations[index] = (existing.Method,
                PosTenderMath.Round(existing.Amount + amount, Decimals),
                string.IsNullOrWhiteSpace(cardRef) ? existing.CardRef : cardRef.Trim());
        }
        else
        {
            _allocations.Add((method, amount,
                string.IsNullOrWhiteSpace(cardRef) ? null : cardRef.Trim()));
        }
        return amount;
    }

    public void Clear(string methodCode)
        => _allocations.RemoveAll(a =>
            string.Equals(a.Method.Code, methodCode, StringComparison.OrdinalIgnoreCase));

    public void ClearAll() => _allocations.Clear();

    /// <summary>The tenders to post. Refuses while under-allocated;
    /// cash handed over above the cash allocation is change.</summary>
    public List<PosTender> BuildTenders(decimal cashTendered = 0m)
    {
        if (!IsBalanced)
            throw new AppError(ErrorCodes.PosTenderMismatch,
                $"Allocations settle {Allocated} but the bill total is {BillTotal}; {Remaining} is still to allocate.");
        var tenders = new List<PosTender>();
        var cashTotal = _allocations.Where(a => a.Method.TenderType == PosTenderTypes.Cash).Sum(a => a.Amount);
        var firstCash = true;
        foreach (var (method, amount, cardRef) in _allocations)
        {
            if (amount <= 0) continue;
            var tender = new PosTender
            {
                TenderType = method.TenderType, Amount = amount,
                PaymentMethodCode = method.Code, CardRef = cardRef
            };
            if (method.TenderType == PosTenderTypes.Cash)
            {
                tender.TenderedAmount = firstCash
                    ? (cashTendered > 0 ? cashTendered : cashTotal)
                    : amount;
                firstCash = false;
            }
            tenders.Add(tender);
        }
        PosTenderMath.ValidateSaleTenders(BillTotal, tenders, HasParty, decimals: Decimals);
        return tenders;
    }

    /// <summary>Commission the allocations will charge, per method —
    /// the payment window shows it before OK so the cashier sees the
    /// net bank leg (gross − commission) the voucher will carry.</summary>
    public decimal CommissionFor(PosPaymentMethod method)
        => PosPaymentMethodMath.CommissionFor(method, AmountFor(method.Code), Decimals);
}

/// <summary>
/// Pure on-screen keypad entry for the POS payment window (and any
/// till amount box): digits and one decimal point append to the
/// current text, a leading zero is replaced, fraction digits stop
/// at the currency's minor unit (KWD 3), backspace removes one
/// character and clear empties. Western digits only, invariant —
/// the amount never depends on the shell language. The percent key
/// is separate: it converts the typed percent of the bill total
/// into an amount (PosDiscountMath.AmountFromPercent).
/// </summary>
public static class PosKeypadMath
{
    public static string Press(string? current, string key, int decimals)
    {
        var text = (current ?? string.Empty).Trim();
        switch (key)
        {
            case "C":
                return string.Empty;
            case "⌫":
                return text.Length == 0 ? text : text[..^1];
            case ".":
                if (text.Contains('.')) return text;
                return text.Length == 0 ? "0." : text + ".";
            default:
                if (key.Length != 1 || !char.IsDigit(key[0])) return text;
                var dot = text.IndexOf('.');
                if (dot >= 0 && text.Length - dot - 1 >= Math.Clamp(decimals, 0, 4))
                    return text;
                if (text is "0" or "-0") return key;
                return text + key;
        }
    }
}

/// <summary>
/// Pure cashier-discount authority math (migration 104) — no I/O, so
/// the till, the checkout and the Kern.Tests facts can never disagree.
///
/// A bill's discount is measured two ways, and the cashier's numeric
/// limit binds BOTH: the EFFECTIVE discount (total discount amount —
/// line discounts plus the bill discount — over the gross lines
/// subtotal) and the MAX LINE discount % on any single line. The
/// authority ceiling is 0 when the cashier does not hold
/// POS.DISCOUNT.OVERRIDE at all (the pre-104 rule: no discounts at the
/// till without the override right); a holder's ceiling is their
/// configured numeric limit, or 100 (no numeric cap) when no limit
/// row exists for them. Anything above the ceiling needs a supervisor
/// override, audited in pos_discount_overrides.
/// </summary>
public static class PosDiscountMath
{
    /// <summary>The measured discount of one bill.</summary>
    public sealed record Measurement(decimal GrossSubtotal, decimal DiscountAmount, decimal EffectivePct, decimal MaxLinePct)
    {
        /// <summary>The figure the limit binds: the larger of the
        /// effective bill % and the largest single-line %.</summary>
        public decimal BindingPct => Math.Max(EffectivePct, MaxLinePct);
        public bool HasDiscount => DiscountAmount > 0m || MaxLinePct > 0m;
    }

    /// <summary>Measures a bill from its lines (qty, unit price, line
    /// discount %) and its absolute bill-discount amount.</summary>
    public static Measurement Measure(IEnumerable<(decimal Qty, decimal UnitPrice, decimal DiscountPct)> lines, decimal billDiscountAmount)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var gross = 0m;
        var lineDiscount = 0m;
        var maxLine = 0m;
        foreach (var (qty, price, pct) in lines)
        {
            var lineGross = qty * price;
            gross += lineGross;
            lineDiscount += decimal.Round(lineGross * pct / 100m, 4, MidpointRounding.AwayFromZero);
            if (pct > maxLine) maxLine = pct;
        }
        var discount = lineDiscount + Math.Max(0m, billDiscountAmount);
        var effective = gross <= 0m ? 0m : decimal.Round(discount / gross * 100m, 4, MidpointRounding.AwayFromZero);
        return new Measurement(
            decimal.Round(gross, 4, MidpointRounding.AwayFromZero),
            decimal.Round(discount, 4, MidpointRounding.AwayFromZero),
            effective, maxLine);
    }

    /// <summary>Bill-discount amount for a keypad-entered percent
    /// of the invoice value (subtotal + tax, before the discount):
    /// the percent clamps to 0..100 and the amount rounds at the
    /// currency's minor unit (KWD 3 decimals), never above the
    /// invoice value itself.</summary>
    public static decimal AmountFromPercent(decimal invoiceValue, decimal percent, int decimals = 2)
    {
        if (invoiceValue <= 0m || percent <= 0m) return 0m;
        var pct = Math.Min(percent, 100m);
        return Math.Min(PosTenderMath.Round(invoiceValue, decimals),
            PosTenderMath.Round(invoiceValue * pct / 100m, decimals));
    }

    /// <summary>The cashier's authority ceiling (%): 0 without the
    /// POS.DISCOUNT.OVERRIDE right; the configured numeric limit for a
    /// holder; 100 (uncapped) for a holder with no limit row.</summary>
    public static decimal Ceiling(bool hasOverridePermission, decimal? numericLimitPct)
        => !hasOverridePermission ? 0m : numericLimitPct ?? 100m;

    /// <summary>True when the measured discount exceeds the ceiling
    /// and therefore needs a supervisor override.</summary>
    public static bool RequiresOverride(Measurement measurement, decimal ceilingPct)
    {
        ArgumentNullException.ThrowIfNull(measurement);
        return measurement.HasDiscount && measurement.BindingPct > ceilingPct;
    }
}
