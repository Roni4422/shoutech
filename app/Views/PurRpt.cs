using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using ShouTech.App.Reporting;
using ShouTech.App.Services;

namespace ShouTech.App.Views.Reports;

// Purchase report catalog (P1): the purchase mirror of SalRpt.cs.
// Every window reads posted documents through RptQuery (PUR net of
// PRT, base currency) and the totals reconcile across the set
// (period net == by-supplier == by-warehouse == by-material total).
// Double-click drills to the supplier statement where a supplier is
// on the row (the RptBase drill hook).

internal static class PurRptUtil
{
    public static RptFlt[] DateFilters() => SalRptUtil.DateFilters();

    public static (DateTime From, DateTime To) Dates(RptFltValues filters)
        => SalRptUtil.Dates(filters);

    // Purchase filters (P1): supplier / cost center / currency choice
    // combos over the company masters; empty = all.
    // Full catalog filter matrix (purchase mirror): supplier /
    // warehouse / material / material group / cost center / currency.
    public static RptFlt[] PurchaseFilters() => new RptFlt[]
    {
        new() { Key = "Supplier", LabelTextKey = "Reports.Filter.Supplier", Kind = RptFltKind.Supplier },
        new() { Key = "Warehouse", LabelTextKey = "Reports.Filter.Warehouse", Kind = RptFltKind.Warehouse },
        new() { Key = "Material", LabelTextKey = "Reports.Filter.Material", Kind = RptFltKind.Material },
        new() { Key = "MaterialGroup", LabelTextKey = "Reports.Filter.MaterialGroup", Kind = RptFltKind.MaterialGroup },
        new() { Key = "CostCenter", LabelTextKey = "Reports.Filter.CostCenter", Kind = RptFltKind.CostCenter },
        new() { Key = "Currency", LabelTextKey = "Reports.Filter.Currency", Kind = RptFltKind.Currency },
    };

    public static RptFlt[] DateAndPurchaseFilters()
        => DateFilters().Concat(PurchaseFilters()).ToArray();

    public static PurFlt PurFltFrom(RptFltValues filters) => new(
        filters.GetString("Supplier"),
        filters.GetString("CostCenter"),
        filters.GetString("Currency"),
        filters.GetString("Warehouse"),
        filters.GetString("Material"),
        filters.GetString("MaterialGroup"));

    /// <summary>Drill: open the row supplier's statement pre-filtered
    /// to that supplier (SupStatementWin.InitialSearch).</summary>
    public static void DrillToSupplierStatement(Window owner, IReadOnlyDictionary<string, object?> row)
    {
        var code = Convert.ToString(row.GetValueOrDefault("PartyCode"), CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(code))
            return;
        // An already-open statement window is re-targeted instead of
        // the drill being discarded by the activator dedupe.
        var existing = System.Windows.Application.Current?.Windows
            .OfType<SupStatementWin>().FirstOrDefault(w => w.IsVisible);
        if (existing is not null)
        {
            existing.Activate();
            _ = existing.ApplyInitialSearchAsync(code);
            return;
        }
        WindowActivator.Show(new SupStatementWin { InitialSearch = code }, owner);
    }
}

/// <summary>Net posted purchases grouped by supplier.</summary>
public sealed class PurBySupWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Purchases.BySupplier",
        TitleTextKey = "Reports.PurchasesBySupplier",
        Columns = new RptCol[]
        {
            new() { Key = "PartyCode", HeaderTextKey = "Reports.Col.PartyCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "PartyName", HeaderTextKey = "Reports.Col.PartyName", Type = RptColType.Text, Width = 220 },
            new() { Key = "DocCount", HeaderTextKey = "Reports.Col.DocCount", Type = RptColType.WholeNumber, Width = 90 },
            new() { Key = "Subtotal", HeaderTextKey = "Reports.Col.Subtotal", Type = RptColType.Money, Width = 125, Format = "N2" },
            new() { Key = "Tax", HeaderTextKey = "Reports.Col.Tax", Type = RptColType.Money, Width = 105, Format = "N2" },
            new() { Key = "Total", HeaderTextKey = "Reports.Col.Total", Type = RptColType.Money, Width = 135, Format = "N2" },
            new() { Key = "PaidBase", HeaderTextKey = "Reports.Col.PaidBase", Type = RptColType.Money, Width = 125, Format = "N2" },
            new() { Key = "OpenBase", HeaderTextKey = "Reports.Col.OpenBase", Type = RptColType.Money, Width = 125, Format = "N2" },
            new() { Key = "SharePct", HeaderTextKey = "Reports.Col.SharePct", Type = RptColType.Percent, Width = 90 },
        },
        Filters = PurRptUtil.DateAndPurchaseFilters()
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var (from, to) = PurRptUtil.Dates(filters);
        var raw = await RptQuery.PurchasesBySupplierAsync(from, to, PurRptUtil.PurFltFrom(filters), ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData { Columns = def.Columns, Rows = rows, Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "PartyName") };
    }

    protected override void OnRowDrill(IReadOnlyDictionary<string, object?> row)
        => PurRptUtil.DrillToSupplierStatement(this, row);
}

/// <summary>Net posted purchases grouped by material.</summary>
public sealed class PurByMatWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Purchases.ByMaterial",
        TitleTextKey = "Reports.PurchasesByMaterial",
        Columns = new RptCol[]
        {
            new() { Key = "MaterialCode", HeaderTextKey = "Reports.Col.MaterialCode", Type = RptColType.Text, Width = 115 },
            new() { Key = "MaterialName", HeaderTextKey = "Reports.Col.MaterialName", Type = RptColType.Text, Width = 220 },
            new() { Key = "Unit", HeaderTextKey = "Reports.Col.Unit", Type = RptColType.Text, Width = 70 },
            new() { Key = "DocCount", HeaderTextKey = "Reports.Col.DocCount", Type = RptColType.WholeNumber, Width = 90 },
            new() { Key = "SupplierCount", HeaderTextKey = "Reports.Col.SupplierCount", Type = RptColType.WholeNumber, Width = 95 },
            new() { Key = "Qty", HeaderTextKey = "Reports.Col.Qty", Type = RptColType.FractionalNumber, Width = 105, Format = "N3" },
            new() { Key = "AvgPrice", HeaderTextKey = "Reports.Col.AvgPrice", Type = RptColType.Money, Width = 115, Format = "N2" },
            new() { Key = "Subtotal", HeaderTextKey = "Reports.Col.Subtotal", Type = RptColType.Money, Width = 125, Format = "N2" },
            new() { Key = "Tax", HeaderTextKey = "Reports.Col.Tax", Type = RptColType.Money, Width = 105, Format = "N2" },
            new() { Key = "Total", HeaderTextKey = "Reports.Col.Total", Type = RptColType.Money, Width = 135, Format = "N2" },
            new() { Key = "LastDate", HeaderTextKey = "Reports.Col.LastPurchaseDate", Type = RptColType.Date, Width = 110 },
        },
        Filters = PurRptUtil.DateAndPurchaseFilters()
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var (from, to) = PurRptUtil.Dates(filters);
        var raw = await RptQuery.PurchasesByMaterialAsync(from, to, PurRptUtil.PurFltFrom(filters), ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData { Columns = def.Columns, Rows = rows, Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "MaterialName", "AvgPrice") };
    }
}

/// <summary>Net purchases per day/month/year (invoices minus returns).</summary>
public sealed class PurPeriodWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Purchases.ByPeriod",
        TitleTextKey = "Reports.PurchasesByPeriod",
        Columns = new RptCol[]
        {
            new() { Key = "Period", HeaderTextKey = "Reports.Col.Period", Type = RptColType.Text, Width = 120 },
            new() { Key = "DocCount", HeaderTextKey = "Reports.Col.DocCount", Type = RptColType.WholeNumber, Width = 100 },
            new() { Key = "Invoiced", HeaderTextKey = "Reports.Col.Invoiced", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Returns", HeaderTextKey = "Reports.Col.Returns", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Net", HeaderTextKey = "Reports.Col.Net", Type = RptColType.Money, Width = 140, Format = "N2" },
        },
        Filters = new RptFlt[]
        {
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(DateTime.Today.Year, 1, 1) },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = DateTime.Today },
            new()
            {
                Key = "Granularity", LabelTextKey = "Reports.Filter.Granularity", Kind = RptFltKind.Choice,
                Choices = new[]
                {
                    new KeyValuePair<string, string>("Month", "Reports.GranularityMonth"),
                    new KeyValuePair<string, string>("Day", "Reports.GranularityDay"),
                    new KeyValuePair<string, string>("Year", "Reports.GranularityYear"),
                }
            },
            new() { Key = "Supplier", LabelTextKey = "Reports.Filter.Supplier", Kind = RptFltKind.Supplier },
            new() { Key = "Warehouse", LabelTextKey = "Reports.Filter.Warehouse", Kind = RptFltKind.Warehouse },
            new() { Key = "Material", LabelTextKey = "Reports.Filter.Material", Kind = RptFltKind.Material },
            new() { Key = "MaterialGroup", LabelTextKey = "Reports.Filter.MaterialGroup", Kind = RptFltKind.MaterialGroup },
            new() { Key = "CostCenter", LabelTextKey = "Reports.Filter.CostCenter", Kind = RptFltKind.CostCenter },
            new() { Key = "Currency", LabelTextKey = "Reports.Filter.Currency", Kind = RptFltKind.Currency },
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var (from, to) = PurRptUtil.Dates(filters);
        var raw = await RptQuery.PurchasesByPeriodAsync(from, to, filters.GetString("Granularity") ?? "Month", PurRptUtil.PurFltFrom(filters), ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData { Columns = def.Columns, Rows = rows, Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "Period") };
    }
}

/// <summary>Net posted purchases grouped by receiving warehouse.</summary>
public sealed class PurByWhWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Purchases.ByWarehouse",
        TitleTextKey = "Reports.PurchasesByWarehouse",
        Columns = new RptCol[]
        {
            new() { Key = "WarehouseCode", HeaderTextKey = "Reports.Col.Warehouse", Type = RptColType.Text, Width = 110 },
            new() { Key = "WarehouseName", HeaderTextKey = "Reports.Col.Name", Type = RptColType.Text, Width = 220 },
            new() { Key = "DocCount", HeaderTextKey = "Reports.Col.DocCount", Type = RptColType.WholeNumber, Width = 100 },
            new() { Key = "Subtotal", HeaderTextKey = "Reports.Col.Subtotal", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Tax", HeaderTextKey = "Reports.Col.Tax", Type = RptColType.Money, Width = 110, Format = "N2" },
            new() { Key = "Total", HeaderTextKey = "Reports.Col.Total", Type = RptColType.Money, Width = 140, Format = "N2" },
        },
        Filters = PurRptUtil.DateAndPurchaseFilters()
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var (from, to) = PurRptUtil.Dates(filters);
        var raw = await RptQuery.PurchasesByWarehouseAsync(from, to, PurRptUtil.PurFltFrom(filters), ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData { Columns = def.Columns, Rows = rows, Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "WarehouseName") };
    }
}

/// <summary>Net posted purchases grouped by material group.</summary>
public sealed class PurByGroupWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Purchases.ByGroup",
        TitleTextKey = "Reports.PurchasesByGroup",
        Columns = new RptCol[]
        {
            new() { Key = "GroupCode", HeaderTextKey = "Reports.Col.GroupCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "GroupName", HeaderTextKey = "Reports.Col.GroupName", Type = RptColType.Text, Width = 220 },
            new() { Key = "DocCount", HeaderTextKey = "Reports.Col.DocCount", Type = RptColType.WholeNumber, Width = 100 },
            new() { Key = "Qty", HeaderTextKey = "Reports.Col.Qty", Type = RptColType.FractionalNumber, Width = 100, Format = "N3" },
            new() { Key = "Subtotal", HeaderTextKey = "Reports.Col.Subtotal", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Tax", HeaderTextKey = "Reports.Col.Tax", Type = RptColType.Money, Width = 110, Format = "N2" },
            new() { Key = "Total", HeaderTextKey = "Reports.Col.Total", Type = RptColType.Money, Width = 140, Format = "N2" },
        },
        Filters = PurRptUtil.DateAndPurchaseFilters()
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var (from, to) = PurRptUtil.Dates(filters);
        var raw = await RptQuery.PurchasesByGroupAsync(from, to, PurRptUtil.PurFltFrom(filters), ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData { Columns = def.Columns, Rows = rows, Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "GroupName") };
    }
}

/// <summary>Posted purchase returns with the invoice they reverse.</summary>
public sealed class PurReturnsWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Purchases.Returns",
        TitleTextKey = "Reports.PurchaseReturns",
        Columns = new RptCol[]
        {
            new() { Key = "DocDate", HeaderTextKey = "Reports.Col.Date", Type = RptColType.Date, Width = 100 },
            new() { Key = "DocNo", HeaderTextKey = "Reports.Col.DocNo", Type = RptColType.Text, Width = 120 },
            new() { Key = "PartyCode", HeaderTextKey = "Reports.Col.PartyCode", Type = RptColType.Text, Width = 100 },
            new() { Key = "PartyName", HeaderTextKey = "Reports.Col.PartyName", Type = RptColType.Text, Width = 200 },
            new() { Key = "OriginalDocNo", HeaderTextKey = "Reports.Col.OriginalDocNo", Type = RptColType.Text, Width = 130 },
            new() { Key = "Subtotal", HeaderTextKey = "Reports.Col.Subtotal", Type = RptColType.Money, Width = 120, Format = "N2" },
            new() { Key = "Tax", HeaderTextKey = "Reports.Col.Tax", Type = RptColType.Money, Width = 100, Format = "N2" },
            new() { Key = "Total", HeaderTextKey = "Reports.Col.Total", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Currency", HeaderTextKey = "Reports.Col.Currency", Type = RptColType.Text, Width = 70 },
        },
        Filters = PurRptUtil.DateAndPurchaseFilters()
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var (from, to) = PurRptUtil.Dates(filters);
        var raw = await RptQuery.PurchaseReturnsAsync(from, to, PurRptUtil.PurFltFrom(filters), ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData { Columns = def.Columns, Rows = rows, Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "PartyName") };
    }

    protected override void OnRowDrill(IReadOnlyDictionary<string, object?> row)
        => PurRptUtil.DrillToSupplierStatement(this, row);
}

/// <summary>Price and discount analysis by material (purchase mirror).</summary>
public sealed class PurPricingWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Purchases.Pricing",
        TitleTextKey = "Reports.PurchasePricing",
        Columns = new RptCol[]
        {
            new() { Key = "MaterialCode", HeaderTextKey = "Reports.Col.MaterialCode", Type = RptColType.Text, Width = 115 },
            new() { Key = "MaterialName", HeaderTextKey = "Reports.Col.MaterialName", Type = RptColType.Text, Width = 220 },
            new() { Key = "Unit", HeaderTextKey = "Reports.Col.Unit", Type = RptColType.Text, Width = 70 },
            new() { Key = "DocCount", HeaderTextKey = "Reports.Col.DocCount", Type = RptColType.WholeNumber, Width = 90 },
            new() { Key = "Qty", HeaderTextKey = "Reports.Col.Qty", Type = RptColType.FractionalNumber, Width = 100, Format = "N3" },
            new() { Key = "Gross", HeaderTextKey = "Reports.Col.Gross", Type = RptColType.Money, Width = 125, Format = "N2" },
            new() { Key = "Discount", HeaderTextKey = "Reports.Col.Discount", Type = RptColType.Money, Width = 115, Format = "N2" },
            new() { Key = "DiscountPct", HeaderTextKey = "Reports.Col.DiscountPct", Type = RptColType.Percent, Width = 100 },
            new() { Key = "Subtotal", HeaderTextKey = "Reports.Col.Subtotal", Type = RptColType.Money, Width = 125, Format = "N2" },
            new() { Key = "AvgPrice", HeaderTextKey = "Reports.Col.AvgPrice", Type = RptColType.Money, Width = 110, Format = "N2" },
            new() { Key = "MinPrice", HeaderTextKey = "Reports.Col.MinPrice", Type = RptColType.Money, Width = 110, Format = "N2" },
            new() { Key = "MaxPrice", HeaderTextKey = "Reports.Col.MaxPrice", Type = RptColType.Money, Width = 110, Format = "N2" },
        },
        Filters = PurRptUtil.DateAndPurchaseFilters()
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var (from, to) = PurRptUtil.Dates(filters);
        var raw = await RptQuery.PurchasePricingAsync(from, to, PurRptUtil.PurFltFrom(filters), ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData { Columns = def.Columns, Rows = rows, Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "MaterialName", "DiscountPct", "AvgPrice", "MinPrice", "MaxPrice") };
    }
}

/// <summary>Open/pending/overdue purchase orders (purchase mirror).</summary>
public sealed class PurOrdersWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Purchases.OrdersOpen",
        TitleTextKey = "Reports.PurchaseOrdersOpen",
        Columns = new RptCol[]
        {
            new() { Key = "DocDate", HeaderTextKey = "Reports.Col.Date", Type = RptColType.Date, Width = 100 },
            new() { Key = "DocNo", HeaderTextKey = "Reports.Col.DocNo", Type = RptColType.Text, Width = 115 },
            new() { Key = "PartyCode", HeaderTextKey = "Reports.Col.PartyCode", Type = RptColType.Text, Width = 100 },
            new() { Key = "PartyName", HeaderTextKey = "Reports.Col.PartyName", Type = RptColType.Text, Width = 200 },
            new() { Key = "DeliveryDate", HeaderTextKey = "Reports.Col.DeliveryDate", Type = RptColType.Date, Width = 110 },
            new() { Key = "Status", HeaderTextKey = "Reports.Col.Status", Type = RptColType.Text, Width = 90 },
            new() { Key = "OrderedQty", HeaderTextKey = "Reports.Col.OrderedQty", Type = RptColType.FractionalNumber, Width = 105, Format = "N3" },
            new() { Key = "ReceivedQty", HeaderTextKey = "Reports.Col.ReceivedQty", Type = RptColType.FractionalNumber, Width = 105, Format = "N3" },
            new() { Key = "RemainingQty", HeaderTextKey = "Reports.Col.RemainingQty", Type = RptColType.FractionalNumber, Width = 105, Format = "N3" },
            new() { Key = "OrderedValue", HeaderTextKey = "Reports.Col.OrderedValue", Type = RptColType.Money, Width = 125, Format = "N2" },
            new() { Key = "RemainingValue", HeaderTextKey = "Reports.Col.RemainingValue", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Currency", HeaderTextKey = "Reports.Col.Currency", Type = RptColType.Text, Width = 70 },
        },
        Filters = PurRptUtil.DateFilters()
            .Concat(new[] { SalRptUtil.StateFilter(overdue: true) })
            .Concat(PurRptUtil.PurchaseFilters()).ToArray()
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var (from, to) = PurRptUtil.Dates(filters);
        var raw = await RptQuery.PurchaseOrdersOpenAsync(from, to, filters.GetString("State"), PurRptUtil.PurFltFrom(filters), ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData { Columns = def.Columns, Rows = rows, Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "PartyName") };
    }
}

/// <summary>Supplier payments and outstanding balances (purchase mirror).</summary>
public sealed class SupPaymentsWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Purchases.Payments",
        TitleTextKey = "Reports.SupplierPayments",
        Columns = new RptCol[]
        {
            new() { Key = "PartyCode", HeaderTextKey = "Reports.Col.PartyCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "PartyName", HeaderTextKey = "Reports.Col.PartyName", Type = RptColType.Text, Width = 230 },
            new() { Key = "Invoiced", HeaderTextKey = "Reports.Col.Invoiced", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Paid", HeaderTextKey = "Reports.Col.Paid", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Balance", HeaderTextKey = "Reports.Col.Balance", Type = RptColType.Money, Width = 140, Format = "N2" },
            new() { Key = "CollectionPct", HeaderTextKey = "Reports.Col.PaymentPct", Type = RptColType.Percent, Width = 110 },
        },
        Filters = PurRptUtil.DateFilters().Concat(new RptFlt[]
        {
            new() { Key = "Supplier", LabelTextKey = "Reports.Filter.Supplier", Kind = RptFltKind.Supplier },
            new() { Key = "Currency", LabelTextKey = "Reports.Filter.Currency", Kind = RptFltKind.Currency },
        }).ToArray()
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var (from, to) = PurRptUtil.Dates(filters);
        var raw = await RptQuery.SupplierPaymentsAsync(from, to, PurRptUtil.PurFltFrom(filters), ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData { Columns = def.Columns, Rows = rows, Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "PartyName", "CollectionPct") };
    }
}
