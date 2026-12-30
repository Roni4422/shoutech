using ShouTech.Domain;
namespace ShouTech.Domain.Entities;

/// <summary>Value kind of a definition-set column (drives editor control, validation and SQL binding).</summary>
public enum DefColumnType
{
    Text,
    Number,
    Integer,
    Bool,
    Date
}

/// <summary>
/// One editable column of a definition set. <see cref="Name"/> is the physical
/// column name and comes ONLY from the static <see cref="DefSets"/> registry —
/// never from user input — so it is safe to interpolate as a SQL identifier
/// after the repository's allow-list check (Phase 4 SqlIdentifier pattern,
/// re-implemented provider-neutrally in Infrastructure because the app-layer
/// helper is not visible to the src projects).
/// </summary>
public sealed record DefColumn(
    string Name,
    DefColumnType Type,
    bool Required = false,
    bool IsLookup = false,
    IReadOnlyList<string>? AllowedValues = null,
    /// <summary>True when the schema column is NOT NULL with a default (e.g. DEFAULT 0 / ''): an unset value binds the type zero instead of NULL.</summary>
    bool HasDefault = false);

/// <summary>
/// Descriptor for one definition set: which table backs it, which columns are
/// editable, which columns form the company-scoped uniqueness key, the fixed
/// (discriminator) values that scope the set inside a shared table, and the
/// PermCat permission codes that gate viewing/managing it.
/// </summary>
public sealed class DefSet
{
    public required string Key { get; init; }
    public required string Table { get; init; }
    /// <summary>Primary-key column. "id" for migration-036 tables; legacy tables differ.</summary>
    public string IdColumn { get; init; } = "id";
    /// <summary>True when the PK is a TEXT guid assigned by the app; false for AUTOINCREMENT/BIGSERIAL keys.</summary>
    public bool IdIsText { get; init; } = true;
    public required IReadOnlyList<DefColumn> Columns { get; init; }
    /// <summary>Columns (in addition to FixedValues keys) forming the uniqueness key within a company.</summary>
    public IReadOnlyList<string> UniqueKeys { get; init; } = Array.Empty<string>();
    /// <summary>Discriminator values written on every insert and matched on every read (e.g. set_kind).</summary>
    public IReadOnlyDictionary<string, string> FixedValues { get; init; } = new Dictionary<string, string>();
    public required string PermissionView { get; init; }
    public required string PermissionManage { get; init; }
    /// <summary>Extra permission codes that also grant manage (e.g. price-list create/update for customer prices).</summary>
    public IReadOnlyList<string> ExtraManagePermissions { get; init; } = Array.Empty<string>();
    public bool HasSoftDelete { get; init; } = true;
    public bool HasActive { get; init; } = true;
    /// <summary>False for legacy tables (units_of_measure, item_attributes) that carry no created_by/updated_at columns.</summary>
    public bool HasAuditColumns { get; init; } = true;
    /// <summary>Also list shared global rows stored with company_id '' (payment-method seeds).</summary>
    public bool IncludeGlobalRows { get; init; }
    public string OrderByColumn { get; init; } = "code";
}

/// <summary>One row of a definition set as exchanged between repository, service and window.</summary>
public sealed class DefRow
{
    public string Id { get; set; } = string.Empty;
    /// <summary>The company that owns the row ('' for shared global seed rows).</summary>
    public string CompanyId { get; set; } = string.Empty;
    public Dictionary<string, object?> Values { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool IsActive { get; set; } = true;
}

/// <summary>
/// Static registry of every definition set served by the generic framework
/// (ribbon completion F1). Keys are the routing strings used by
/// DefManagerWin.For(string).
/// </summary>
public static class DefSets
{
    public const string VoucherTypes = "VoucherTypes";
    public const string SecurityTypes = "SecurityTypes";
    public const string PaymentTypes = "PaymentTypes";
    public const string InvoiceDefinitions = "InvoiceDefinitions";
    public const string OrderDefinitions = "OrderDefinitions";
    public const string PaymentMethods = "PaymentMethods";
    public const string PosTerminals = "PosTerminals";
    public const string Areas = "Areas";
    public const string PartyTargets = "PartyTargets";
    public const string RepTargets = "RepTargets";
    public const string ItemDiscounts = "ItemDiscounts";
    public const string CustomerDiscounts = "CustomerDiscounts";
    public const string PosDiscounts = "PosDiscounts";
    public const string CustomerPrices = "CustomerPrices";
    public const string Devices = "Devices";
    public const string DeviceRoutes = "DeviceRoutes";
    public const string Drivers = "Drivers";
    public const string DeliveryPrices = "DeliveryPrices";
    public const string CustomFields = "CustomFields";
    public const string UnitsOfMeasure = "UnitsOfMeasure";
    public const string ItemSpecs = "ItemSpecs";

    private static DefColumn T(string name, bool required = false, bool lookup = false, IReadOnlyList<string>? allowed = null)
        => new(name, DefColumnType.Text, required, lookup, allowed);
    private static DefColumn N(string name, bool required = false) => new(name, DefColumnType.Number, required);
    private static DefColumn I(string name, bool required = false) => new(name, DefColumnType.Integer, required);
    private static DefColumn B(string name) => new(name, DefColumnType.Bool);
    private static DefColumn D(string name, bool required = false) => new(name, DefColumnType.Date, required);

    private static DefSet DocTypes(string key, string kind, string view, string manage, bool includeGlobalRows = false) => new()
    {
        Key = key,
        Table = "doc_type_definitions",
        // name_en is NOT NULL in the schema but not required in the
        // editor: an Arabic name alone saves (the service mirrors it
        // into name_en), like every other card in the program.
        Columns = new[] { T("code", required: true), T("name_en"), T("name_ar"), T("gl_account_code", lookup: true) },
        UniqueKeys = new[] { "code" },
        FixedValues = new Dictionary<string, string> { ["set_kind"] = kind },
        PermissionView = view,
        PermissionManage = manage,
        IncludeGlobalRows = includeGlobalRows,
        OrderByColumn = "code"
    };

    /// <summary>
    /// Built-in voucher types (Man 2026-12-25): every voucher family
    /// the program posts, seeded as shared global rows by migration
    /// 210 so the Voucher Types window opens showing all of them
    /// instead of an empty table. The code is the document series
    /// prefix movements carry (JV-1, RCV-1, ...), which is how the
    /// delete guard counts a type's movements. Core types are never
    /// deleted; company-added types may be deleted only while they
    /// have no movements.
    /// </summary>
    public static readonly IReadOnlyList<(string Code, string NameEn)> BuiltInVoucherTypes = new[]
    {
        ("JV", "General Journal Voucher"),
        ("DJV", "Daily Journal Voucher"),
        ("RCV", "Receipt Voucher"),
        ("PAY", "Payment Voucher"),
        ("CHQ", "Cheque Voucher"),
        ("CSH", "Cash Journal Voucher"),
        ("AST-DEP", "Depreciation Voucher"),
    };

    public static bool IsBuiltInVoucherType(string? code)
        => code is not null && BuiltInVoucherTypes.Any(
            t => string.Equals(t.Code, code.Trim(), StringComparison.OrdinalIgnoreCase));

    private static DefSet Targets(string key, string ownerKind, string view, string manage) => new()
    {
        Key = key,
        Table = "targets",
        Columns = new[]
        {
            T("owner_code", required: true, lookup: true),
            T("period_kind", required: true, allowed: new[] { "M", "Q", "Y" }),
            D("period_start", required: true),
            N("target_amount", required: true)
        },
        UniqueKeys = new[] { "owner_code", "period_kind", "period_start" },
        FixedValues = new Dictionary<string, string> { ["owner_kind"] = ownerKind },
        PermissionView = view,
        PermissionManage = manage,
        HasActive = false,
        HasSoftDelete = false,
        OrderByColumn = "owner_code"
    };

    private static DefSet Discounts(string key, string scope, string view, string manage) => new()
    {
        Key = key,
        Table = "discount_rules",
        Columns = new[] { T("target_code", required: true, lookup: true), N("discount_pct", required: true), N("min_qty") with { HasDefault = true } },
        UniqueKeys = new[] { "target_code" },
        FixedValues = new Dictionary<string, string> { ["scope"] = scope },
        PermissionView = view,
        PermissionManage = manage,
        OrderByColumn = "target_code"
    };

    public static readonly IReadOnlyDictionary<string, DefSet> All = new Dictionary<string, DefSet>(StringComparer.OrdinalIgnoreCase)
    {
        [VoucherTypes] = DocTypes(VoucherTypes, "VOUCHER", "VCH.VOUCHER.VIEW", "VCH.VOUCHER.UPDATE", includeGlobalRows: true),
        [SecurityTypes] = DocTypes(SecurityTypes, "SECURITY", "VCH.SECURITY.VIEW", "VCH.SECURITY.MANAGE"),
        [PaymentTypes] = DocTypes(PaymentTypes, "PAYMENT", "VCH.VOUCHER.VIEW", "VCH.VOUCHER.UPDATE"),
        [InvoiceDefinitions] = DocTypes(InvoiceDefinitions, "INVOICE", "SALES.INVOICE.VIEW", "SALES.INVOICE.UPDATE"),
        [OrderDefinitions] = DocTypes(OrderDefinitions, "ORDER", "SALES.ORDER.VIEW", "SALES.ORDER.UPDATE"),
        [PaymentMethods] = new DefSet
        {
            Key = PaymentMethods,
            Table = "payment_methods",
            Columns = new[]
            {
                T("code", required: true), T("name_en", required: true), T("name_ar"),
                T("kind", required: true, allowed: new[] { "Cash", "BankTransfer", "Cheque", "Card", "Other" }),
                T("gl_account_code", lookup: true), T("settlement_bank_code", lookup: true),
                N("commission_pct") with { HasDefault = true }, N("commission_fixed") with { HasDefault = true },
                N("commission_cap") with { HasDefault = true },
                T("commission_account_code", lookup: true),
                B("requires_reference"), B("is_pos_enabled"), I("pos_sort_order") with { HasDefault = true },
                T("shortcut")
            },
            UniqueKeys = new[] { "code" },
            PermissionView = "VCH.VOUCHER.VIEW",
            PermissionManage = "VCH.PAYMENT_METHOD.MANAGE",
            IncludeGlobalRows = true,
            OrderByColumn = "code"
        },
        [PosTerminals] = new DefSet
        {
            Key = PosTerminals,
            Table = "pos_terminals",
            Columns = new[] { T("code", required: true), T("name_en", required: true), T("name_ar"), T("warehouse_code", lookup: true), T("cash_account_code", lookup: true) },
            UniqueKeys = new[] { "code" },
            PermissionView = "POS.TERMINAL.VIEW",
            PermissionManage = "POS.TERMINAL.MANAGE",
            OrderByColumn = "code"
        },
        [Areas] = new DefSet
        {
            Key = Areas,
            Table = "areas",
            Columns = new[] { T("code", required: true), T("name_en", required: true), T("name_ar"), T("parent_id") },
            UniqueKeys = new[] { "code" },
            PermissionView = "DELIVERY.ORDER.VIEW",
            PermissionManage = "REP.ROUTE.MANAGE",
            OrderByColumn = "code"
        },
        [PartyTargets] = Targets(PartyTargets, "PARTY", "CRM.CUSTOMER_TARGET.VIEW", "CRM.CUSTOMER_TARGET.MANAGE"),
        [RepTargets] = Targets(RepTargets, "REP", "REP.TARGET.VIEW", "REP.TARGET.MANAGE"),
        [ItemDiscounts] = Discounts(ItemDiscounts, "ITEM", "INV.DISCOUNT.VIEW", "INV.DISCOUNT.MANAGE"),
        [CustomerDiscounts] = Discounts(CustomerDiscounts, "CUSTOMER", "CRM.CUSTOMER_DISCOUNT.VIEW", "CRM.CUSTOMER_DISCOUNT.MANAGE"),
        [PosDiscounts] = Discounts(PosDiscounts, "POS", "POS.DISCOUNT.MANAGE", "POS.DISCOUNT.MANAGE"),
        [CustomerPrices] = new DefSet
        {
            Key = CustomerPrices,
            Table = "customer_prices",
            Columns = new[] { T("party_code", required: true, lookup: true), T("item_code", required: true, lookup: true), N("price", required: true) },
            UniqueKeys = new[] { "party_code", "item_code" },
            PermissionView = "CRM.CUSTOMER_PRICING.VIEW",
            PermissionManage = "CRM.CUSTOMER_PRICING.MANAGE",
            ExtraManagePermissions = new[] { "INV.PRICELIST.CREATE", "INV.PRICELIST.UPDATE" },
            OrderByColumn = "party_code"
        },
        [Devices] = new DefSet
        {
            Key = Devices,
            Table = "handheld_devices",
            Columns = new[] { T("code", required: true), T("name_en", required: true), T("name_ar"), T("rep_code", lookup: true), T("device_serial") },
            UniqueKeys = new[] { "code" },
            PermissionView = "REP.DEVICE.VIEW",
            PermissionManage = "REP.DEVICE.MANAGE",
            OrderByColumn = "code"
        },
        [DeviceRoutes] = new DefSet
        {
            Key = DeviceRoutes,
            Table = "device_routes",
            Columns = new[]
            {
                T("device_code", required: true, lookup: true), T("rep_code", lookup: true), T("area_code", lookup: true),
                I("weekday", required: true), I("visit_order") with { HasDefault = true }, T("party_code", lookup: true)
            },
            UniqueKeys = Array.Empty<string>(),
            PermissionView = "REP.ROUTE.VIEW",
            PermissionManage = "REP.ROUTE.MANAGE",
            HasActive = false,
            HasSoftDelete = false,
            OrderByColumn = "device_code"
        },
        [Drivers] = new DefSet
        {
            Key = Drivers,
            Table = "drivers",
            Columns = new[] { T("code", required: true), T("name_en", required: true), T("name_ar"), T("phone"), T("vehicle_no"), T("license_no") },
            UniqueKeys = new[] { "code" },
            PermissionView = "DELIVERY.DRIVER.VIEW",
            PermissionManage = "DELIVERY.DRIVER.MANAGE",
            OrderByColumn = "code"
        },
        [DeliveryPrices] = new DefSet
        {
            Key = DeliveryPrices,
            Table = "delivery_prices",
            Columns = new[] { T("area_code", required: true, lookup: true), N("price", required: true), N("min_order") with { HasDefault = true } },
            UniqueKeys = new[] { "area_code" },
            PermissionView = "DELIVERY.PRICING.VIEW",
            PermissionManage = "DELIVERY.PRICING.MANAGE",
            OrderByColumn = "area_code"
        },
        [CustomFields] = new DefSet
        {
            Key = CustomFields,
            Table = "custom_field_definitions",
            Columns = new[]
            {
                T("entity_kind", required: true), T("field_code", required: true), T("name_en", required: true), T("name_ar"),
                T("field_type", required: true, allowed: new[] { "TEXT", "NUMBER", "DATE", "BOOL" }), B("is_required")
            },
            UniqueKeys = new[] { "entity_kind", "field_code" },
            PermissionView = "SYS.CUSTOM_FIELDS.MANAGE",
            PermissionManage = "SYS.CUSTOM_FIELDS.MANAGE",
            OrderByColumn = "entity_kind"
        },
        // Existing table (migration 001): uom_id INTEGER PK, company_id, uom_code,
        // is_active, is_deleted. Migration 121 added name_en/name_ar (R4):
        // units carry human names like every benchmark's, not codes alone.
        // PostgreSQL stores company_id as uuid there (legacy schema);
        // the repository binds the company string as-is, matching SQLite.
        [UnitsOfMeasure] = new DefSet
        {
            Key = UnitsOfMeasure,
            Table = "units_of_measure",
            IdColumn = "uom_id",
            IdIsText = false,
            Columns = new[] { T("uom_code", required: true), T("name_en"), T("name_ar") },
            UniqueKeys = new[] { "uom_code" },
            PermissionView = "SYS.SETTINGS.VIEW",
            PermissionManage = "SYS.SETTINGS.UPDATE",
            HasAuditColumns = false,
            OrderByColumn = "uom_code"
        },
        // Existing table (migration 013/015): attr_id INTEGER PK, company_id,
        // item_id, attr_key, attr_value, attr_group, sort_order — the table
        // has NO is_active / is_deleted columns, so this set hard-deletes and
        // has no activate toggle (documented deviation from the generic shape).
        [ItemSpecs] = new DefSet
        {
            Key = ItemSpecs,
            Table = "item_attributes",
            IdColumn = "attr_id",
            IdIsText = false,
            Columns = new[]
            {
                new DefColumn("item_id", DefColumnType.Integer, Required: true, IsLookup: true),
                T("attr_key", required: true), T("attr_value") with { HasDefault = true }, T("attr_group") with { HasDefault = true }, I("sort_order") with { HasDefault = true }
            },
            UniqueKeys = new[] { "item_id", "attr_key" },
            PermissionView = "SYS.SETTINGS.VIEW",
            PermissionManage = "SYS.SETTINGS.UPDATE",
            HasActive = false,
            HasSoftDelete = false,
            HasAuditColumns = false,
            OrderByColumn = "item_id"
        }
    };

    public static DefSet Get(string key)
    {
        if (key is not null && All.TryGetValue(key, out var set))
            return set;
        throw new ArgumentException($"Unknown definition set '{key}'.", nameof(key));
    }
}

// ---------------------------------------------------------------------------
// Dedicated-module entities (installments, loyalty, delivery)
// ---------------------------------------------------------------------------

public static class InstallmentStatuses
{
    public const string Active = "Active";
    public const string Completed = "Completed";
    public const string Cancelled = "Cancelled";
    public static readonly IReadOnlyList<string> All = new[] { Active, Completed, Cancelled };
}

public static class ScheduleStatuses
{
    public const string Due = "Due";
    public const string Partial = "Partial";
    public const string Paid = "Paid";
    public static readonly IReadOnlyList<string> All = new[] { Due, Partial, Paid };
}

/// <summary>Man 2026-12-30: an installment plan is either independent
/// tracking (schedule + alerts only, never linked to an invoice or a
/// later voucher and never posting money) or advanced/source-linked
/// (one active plan on a posted invoice, settled only through the
/// receipt/payment voucher cycle). The manual down payment is kept
/// in both modes and may be zero.</summary>
public static class InstallmentModes
{
    public const string Independent = "Independent";
    public const string Advanced = "Advanced";
    public static readonly IReadOnlyList<string> All = new[] { Independent, Advanced };
    public static bool IsAdvanced(string? mode) =>
        string.Equals(mode, Advanced, StringComparison.OrdinalIgnoreCase);
}

/// <summary>How one installment collection row came to exist.
/// Tracking rows are manual marks on an independent plan and carry
/// no journal/ledger money. AdvancedVoucher rows were opened from a
/// schedule row into a receipt/payment voucher; ExternalVoucher rows
/// are reflections of a voucher allocated to the source invoice.
/// Legacy rows predate migration 217 and keep their posted journal.</summary>
public static class InstallmentCollectionKinds
{
    public const string Tracking = "Tracking";
    public const string AdvancedVoucher = "AdvancedVoucher";
    public const string ExternalVoucher = "ExternalVoucher";
    public const string Legacy = "Legacy";
    public static readonly IReadOnlyList<string> All =
        new[] { Tracking, AdvancedVoucher, ExternalVoucher, Legacy };
}

/// <summary>Stable identity of the invoice an advanced plan is bound
/// to. DocTable is SALES or PURCHASE (the payment_allocations
/// vocabulary); DocId is the document row id, never free text.</summary>
public sealed record InstallmentSourceRef(string DocTable, long DocId, string? DocKind = null);

/// <summary>Authoritative source-invoice facts queried when the
/// Installments window opens from an invoice (Man 2026-12-30):
/// identity, party, currency, totals, live remaining amount, due
/// date and the active advanced plan already bound to it, if any.</summary>
public sealed record InstallmentSourceDocument(
    string DocTable,
    long DocId,
    string DocKind,
    string DocNo,
    DateOnly DocDate,
    DateOnly? DueDate,
    string Status,
    long? PartyId,
    string PartyCode,
    string PartyName,
    string PartyType,
    string CurrencyCode,
    decimal GrandTotal,
    decimal PaidAmount,
    decimal RemainingAmount,
    string? ActivePlanId);

/// <summary>Whose amount is being installmented (Man 2026-12-25):
/// a customer, a supplier, an employee who took a large advance, or
/// any chart account. The type drives the collection posting
/// direction and the party-ledger kind.</summary>
public static class InstallmentPartyTypes
{
    public const string Customer = "Customer";
    public const string Supplier = "Supplier";
    public const string Employee = "Employee";
    public const string Account = "Account";
    public static readonly IReadOnlyList<string> All = new[] { Customer, Supplier, Employee, Account };

    /// <summary>Money direction of a schedule payment: customers and
    /// employee advances are collected in; suppliers are paid out;
    /// a plain account defaults to collected in.</summary>
    public static bool CollectsIn(string? partyType) =>
        !string.Equals(partyType, Supplier, StringComparison.OrdinalIgnoreCase);
}

public static class InstallmentFrequencies
{
    public const string Weekly = "Weekly";
    public const string Monthly = "Monthly";
    public const string Quarterly = "Quarterly";
    public static readonly IReadOnlyList<string> All = new[] { Weekly, Monthly, Quarterly };

    public static DateOnly Advance(DateOnly date, string? frequency, int steps) =>
        string.Equals(frequency, Weekly, StringComparison.OrdinalIgnoreCase) ? date.AddDays(7 * steps)
        : string.Equals(frequency, Quarterly, StringComparison.OrdinalIgnoreCase) ? date.AddMonths(3 * steps)
        : date.AddMonths(steps);
}

/// <summary>An installment plan header; its schedule rows sum to TotalAmount - DownPayment.</summary>
public sealed class InstallmentPlan
{
    public string Id { get; set; } = string.Empty;
    public string PartyCode { get; set; } = string.Empty;
    /// <summary>Customer / Supplier / Employee / Account (migration 211).</summary>
    public string PartyType { get; set; } = InstallmentPartyTypes.Customer;
    /// <summary>Account name snapshot shown in alerts (migration 211).</summary>
    public string? PartyName { get; set; }
    /// <summary>GL contra account for Employee/Account plans and an
    /// optional override for parties (migration 211).</summary>
    public string? AccountCode { get; set; }
    public string? CurrencyCode { get; set; }
    public string Frequency { get; set; } = InstallmentFrequencies.Monthly;
    /// <summary>Alert lead: warn this many days before the due date
    /// (0 = same day, 1, 2, 7 = a week; Man 2026-12-25).</summary>
    public int AlertDaysBefore { get; set; } = 1;
    /// <summary>Legacy/free reference text. It is never the source
    /// identity of a new advanced plan (migration 217).</summary>
    public string? DocRef { get; set; }
    /// <summary>Independent (tracking only) or Advanced
    /// (source-linked), migration 217. Old plans default to
    /// Independent and keep every amount/status they had.</summary>
    public string Mode { get; set; } = InstallmentModes.Independent;
    public string? SourceDocTable { get; set; }
    public string? SourceDocKind { get; set; }
    public long? SourceDocId { get; set; }
    public string? SourceDocNo { get; set; }
    public long? SourcePartyId { get; set; }
    public decimal? SourceTotalAmount { get; set; }
    public decimal? SourcePaidAtCreation { get; set; }
    public DateOnly? SourceDueDate { get; set; }
    /// <summary>True when the manual down payment was already paid
    /// before the plan was activated (its money is therefore already
    /// inside the invoice paid_amount). False means the down payment
    /// is still to be collected/paid through a voucher and the first
    /// voucher allocation covers it before the schedule rows. Zero
    /// down payment needs neither.</summary>
    public bool DownPaymentCovered { get; set; }
    /// <summary>Part of an uncovered down payment already covered by
    /// voucher allocations (posted minus released).</summary>
    public decimal DownPaymentCoveredAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public decimal DownPayment { get; set; }
    public int InstallmentCount { get; set; }
    public DateOnly StartDate { get; set; }
    public string Status { get; set; } = InstallmentStatuses.Active;
    public string? Notes { get; set; }
    public decimal PaidTotal { get; set; }
    public decimal Remaining => TotalAmount - DownPayment - PaidTotal;
    /// <summary>Down payment still owed through a voucher (zero when
    /// it was already paid, fully covered, or there is none).</summary>
    public decimal DownPaymentRemaining => DownPaymentCovered
        ? 0m
        : Math.Max(0m, DownPayment - DownPaymentCoveredAmount);
    public bool IsAdvanced => InstallmentModes.IsAdvanced(Mode);
    public string DisplayName => string.IsNullOrWhiteSpace(PartyName) ? PartyCode : PartyName!;
    public string SourceDisplay => IsAdvanced
        ? $"{SourceDocKind} {SourceDocNo}".Trim()
        : DocRef ?? string.Empty;
}

/// <summary>One due-installment alert: the account, the amount still
/// owed on the row and its due date (Man 2026-12-25).</summary>
public sealed record InstallmentDueAlert(
    string PlanId, string ScheduleId, string PartyType, string PartyCode,
    string PartyName, int Seq, DateOnly DueDate, decimal Remaining,
    string? CurrencyCode, int AlertDaysBefore, bool Overdue,
    string Mode = InstallmentModes.Independent, string? SourceDocNo = null);

/// <summary>A party/account resolved from a typed name fragment.</summary>
public sealed record InstallmentPartyMatch(
    string PartyType, string PartyCode, string PartyName, string? AccountCode);

public sealed class InstallmentScheduleRow
{
    public string Id { get; set; } = string.Empty;
    public string InstallmentId { get; set; } = string.Empty;
    public int Seq { get; set; }
    public DateOnly DueDate { get; set; }
    public decimal Amount { get; set; }
    public decimal PaidAmount { get; set; }
    public DateOnly? PaidDate { get; set; }
    public string Status { get; set; } = ScheduleStatuses.Due;
    /// <summary>Last day the due alert was shown, so it never
    /// repeats within the same day (migration 211).</summary>
    public DateOnly? LastAlertDate { get; set; }
    public decimal Remaining => Amount - PaidAmount;
    public bool IsOverdue(DateOnly today) => Remaining > 0 && DueDate < today;
    /// <summary>Grid status: an unpaid row past its due date reads
    /// Overdue instead of Due (display only, never persisted).</summary>
    public string DisplayStatus =>
        IsOverdue(DateOnly.FromDateTime(AppClock.Today)) ? "Overdue" : Status;
}

/// <summary>One installment collection (migration 196): the money
/// receipt behind a schedule payment — cash/bank account, currency,
/// party-ledger row and GL journal entry — so it can be audited and
/// reversed exactly. Status: Posted / Reversed.</summary>
public sealed class InstallmentCollection
{
    public string Id { get; set; } = string.Empty;
    public string InstallmentId { get; set; } = string.Empty;
    public string ScheduleId { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public DateOnly PaidDate { get; set; }
    public string CashAccountCode { get; set; } = string.Empty;
    public string CurrencyCode { get; set; } = string.Empty;
    public decimal ExchangeRate { get; set; } = 1m;
    public long? PartyLedgerId { get; set; }
    public Guid? JournalEntryId { get; set; }
    public string Status { get; set; } = "Posted";
    /// <summary>Caller-supplied duplicate guard (migration 214):
    /// one key posts at most once per company; a retry with the
    /// same key returns the original collection.</summary>
    public string? IdempotencyKey { get; set; }
    /// <summary>Tracking / AdvancedVoucher / ExternalVoucher /
    /// Legacy (migration 217).</summary>
    public string CollectionKind { get; set; } = InstallmentCollectionKinds.Legacy;
    /// <summary>Schedule row, or DownPayment when a voucher first
    /// covers an uncovered manual down payment.</summary>
    public string AllocationTarget { get; set; } = "Schedule";
    public string? SourceDocTable { get; set; }
    public long? SourceDocId { get; set; }
    public string? SourceDocNo { get; set; }
    public string? PaymentAllocationId { get; set; }
    public string? VoucherDocKind { get; set; }
    public string? VoucherDocNo { get; set; }
    /// <summary>Amount released back by a voucher reversal or
    /// unallocation. Every allocation total subtracts it, so no
    /// phantom amount can remain (migration 217).</summary>
    public decimal ReleasedAmount { get; set; }
    public decimal NetAmount => Status == "Posted" ? Amount - ReleasedAmount : 0m;
}

/// <summary>Result of collecting an installment: the updated schedule
/// row plus the GL journal and party-ledger identities the collection
/// posted (Dr cash/bank, Cr receivable).</summary>
public sealed record InstallmentCollectionResult(
    InstallmentScheduleRow Row,
    string CollectionId,
    Guid JournalEntryId,
    string JournalDocumentNumber,
    long? PartyLedgerId,
    decimal AllocatedAmount);

public sealed class LoyaltyAccount
{
    public string Id { get; set; } = string.Empty;
    public string PartyCode { get; set; } = string.Empty;
    public decimal PointsBalance { get; set; }
}

public sealed class LoyaltyEntry
{
    public string Id { get; set; } = string.Empty;
    public string AccountId { get; set; } = string.Empty;
    public DateOnly EntryDate { get; set; }
    public decimal Points { get; set; }
    public string? DocRef { get; set; }
    public string? Notes { get; set; }
}

public static class DeliveryStatuses
{
    public const string Pending = "Pending";
    public const string Assigned = "Assigned";
    public const string Delivered = "Delivered";
    public const string Cancelled = "Cancelled";
    public const string Returned = "Returned";
    public static readonly IReadOnlyList<string> All = new[] { Pending, Assigned, Delivered, Cancelled, Returned };

    /// <summary>Allowed forward transitions (status flow enforced in the service).
    /// Returned (sales cycle W4): a dispatched (Assigned) or completed
    /// (Delivered) run whose goods came back; terminal like Cancelled.</summary>
    public static bool CanTransition(string from, string to) => (from, to) switch
    {
        (Pending, Assigned) => true,
        (Pending, Cancelled) => true,
        (Assigned, Delivered) => true,
        (Assigned, Cancelled) => true,
        (Assigned, Pending) => true,
        (Assigned, Returned) => true,
        (Delivered, Returned) => true,
        _ => false
    };
}

public sealed class DeliveryRequest
{
    public string Id { get; set; } = string.Empty;
    public int DocNo { get; set; }
    public DateOnly RequestDate { get; set; }
    public string? PartyCode { get; set; }
    public string? Address { get; set; }
    public string? AreaCode { get; set; }
    public string? DriverCode { get; set; }
    public string Status { get; set; } = DeliveryStatuses.Pending;
    public decimal Amount { get; set; }
    public string? Notes { get; set; }

    // Sales cycle W4 (migration 096): traceability to the shipped sales
    // document, the vehicle used, and proof of delivery.
    /// <summary>sales_documents.doc_id of the shipped document, when linked.</summary>
    public long? SalesDocId { get; set; }
    /// <summary>Kind of the shipped sales document ('DLV').</summary>
    public string? SalesDocKind { get; set; }
    /// <summary>Vehicle that carried the delivery; defaults from the assigned driver's card, editable.</summary>
    public string? VehicleNo { get; set; }
    /// <summary>Proof-of-delivery timestamp (ISO text), stamped when the request is delivered.</summary>
    public string? DeliveredAt { get; set; }
    /// <summary>Name of the person who received the goods (proof of delivery).</summary>
    public string? ReceivedBy { get; set; }
    /// <summary>Optional receiver signature image (PNG bytes).</summary>
    public byte[]? SignatureImage { get; set; }
}

public sealed class DriverSettlement
{
    public string Id { get; set; } = string.Empty;
    public string DriverCode { get; set; } = string.Empty;
    public DateOnly SettleDate { get; set; }
    public decimal CollectedAmount { get; set; }
    public decimal FeesAmount { get; set; }
    public decimal NetAmount { get; set; }
    public string Status { get; set; } = "Open";
}
