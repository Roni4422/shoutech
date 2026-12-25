using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShouTech.App.Reporting;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views.Reports;

// Sales report catalog completion (sales spec section 13): the five
// classes that had no window at the formula-upgrade base. Every
// window reads posted documents through RptQuery and totals reconcile
// across the set (period net == by-customer == by-warehouse).

internal static class SalRptUtil
{
    public static RptFlt[] DateFilters() => new RptFlt[]
    {
        new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1) },
        new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today },
    };

    public static (DateTime From, DateTime To) Dates(RptFltValues filters)
        => (filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1)),
            filters.GetDateOr("To", AppClock.Today));

    // Sales filters (S2-R1): customer / rep / cost center / currency
    // choice combos over the company masters; empty = all. No
    // project filter: sales_documents has no project column.
    // Full catalog filter matrix: customer / rep / warehouse /
    // item / cost center / currency. No items-group filter:
    // owner 2026-12-18, the group field is not essential in most
    // windows (kept only on MatCard, the items-group window and
    // group-policy invocation). Status is
    // offered where it varies (invoice list, open orders/deliveries);
    // aggregate reports are posted-only by definition.
    public static RptFlt[] SalesFilters() => new RptFlt[]
    {
        new() { Key = "Customer", LabelTextKey = "Reports.Filter.Customer", Kind = RptFltKind.Customer },
        new() { Key = "Rep", LabelTextKey = "Reports.Filter.Rep", Kind = RptFltKind.Rep },
        new() { Key = "Warehouse", LabelTextKey = "Reports.Filter.Warehouse", Kind = RptFltKind.Warehouse },
        new() { Key = "Item", LabelTextKey = "Reports.Filter.Item", Kind = RptFltKind.Item },
        new() { Key = "CostCenter", LabelTextKey = "Reports.Filter.CostCenter", Kind = RptFltKind.CostCenter },
        new() { Key = "Currency", LabelTextKey = "Reports.Filter.Currency", Kind = RptFltKind.Currency },
    };

    public static RptFlt StateFilter(bool overdue) => new()
    {
        Key = "State", LabelTextKey = "Reports.Filter.Status", Kind = RptFltKind.Choice,
        Choices = overdue
            ? new[]
            {
                new KeyValuePair<string, string>("Open", "Reports.StateOpen"),
                new KeyValuePair<string, string>("Overdue", "Reports.StateOverdue"),
                new KeyValuePair<string, string>("Completed", "Reports.StateCompleted"),
                new KeyValuePair<string, string>("", "Reports.Filter.All"),
            }
            : new[]
            {
                new KeyValuePair<string, string>("Open", "Reports.StateOpen"),
                new KeyValuePair<string, string>("Completed", "Reports.StateCompleted"),
                new KeyValuePair<string, string>("", "Reports.Filter.All"),
            }
    };

    /// <summary>Contract rows carry no rep/cost-center columns, so
    /// that window offers only the two filters it can honour.</summary>
    public static RptFlt[] ContractFilters() => new RptFlt[]
    {
        new() { Key = "Customer", LabelTextKey = "Reports.Filter.Customer", Kind = RptFltKind.Customer },
        new() { Key = "Currency", LabelTextKey = "Reports.Filter.Currency", Kind = RptFltKind.Currency },
    };

    public static RptFlt[] DateAndSalesFilters()
        => DateFilters().Concat(SalesFilters()).ToArray();

    public static SalFlt SalFltFrom(RptFltValues filters) => new(
        filters.GetString("Customer"),
        filters.GetString("Rep"),
        filters.GetString("CostCenter"),
        filters.GetString("Currency"),
        filters.GetString("Warehouse"),
        filters.GetString("Item"),
        // No items-group filter in any sales report window (owner
        // 2026-12-18); the backend parameter stays null = all, so
        // saved filter preferences naming it are simply ignored.
        null);

}

/// <summary>Net sales per day/month/year (invoices minus returns).</summary>
public sealed class SalPeriodWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Sales.ByPeriod",
        TitleTextKey = "Reports.SalesByPeriod",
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
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1) },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today },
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
            new() { Key = "Customer", LabelTextKey = "Reports.Filter.Customer", Kind = RptFltKind.Customer },
            new() { Key = "Rep", LabelTextKey = "Reports.Filter.Rep", Kind = RptFltKind.Rep },
            new() { Key = "Warehouse", LabelTextKey = "Reports.Filter.Warehouse", Kind = RptFltKind.Warehouse },
            new() { Key = "Item", LabelTextKey = "Reports.Filter.Item", Kind = RptFltKind.Item },
                new() { Key = "CostCenter", LabelTextKey = "Reports.Filter.CostCenter", Kind = RptFltKind.CostCenter },
            new() { Key = "Currency", LabelTextKey = "Reports.Filter.Currency", Kind = RptFltKind.Currency },
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var (from, to) = SalRptUtil.Dates(filters);
        var raw = await RptQuery.SalesByPeriodAsync(from, to, filters.GetString("Granularity") ?? "Month", SalRptUtil.SalFltFrom(filters), ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData { Columns = def.Columns, Rows = rows, Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "Period") };
    }
}

/// <summary>Posted sales grouped by customer.</summary>
public sealed class SalByCustWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Sales.ByCustomer",
        TitleTextKey = "Reports.SalesByCustomer",
        Columns = new RptCol[]
        {
            new() { Key = "PartyCode", HeaderTextKey = "Reports.Col.PartyCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "PartyName", HeaderTextKey = "Reports.Col.PartyName", Type = RptColType.Text, Width = 240 },
            new() { Key = "DocCount", HeaderTextKey = "Reports.Col.DocCount", Type = RptColType.WholeNumber, Width = 100 },
            new() { Key = "Subtotal", HeaderTextKey = "Reports.Col.Subtotal", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Tax", HeaderTextKey = "Reports.Col.Tax", Type = RptColType.Money, Width = 110, Format = "N2" },
            new() { Key = "Invoiced", HeaderTextKey = "Reports.Col.Invoiced", Type = RptColType.Money, Width = 140, Format = "N2" },
            new() { Key = "Returns", HeaderTextKey = "Reports.Col.Returns", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Actual", HeaderTextKey = "Reports.Col.Total", Type = RptColType.Money, Width = 150, Format = "N2" },
            new() { Key = "SharePct", HeaderTextKey = "Reports.Col.SharePct", Type = RptColType.Percent, Width = 100, Format = "N2" },
            new() { Key = "LastDate", HeaderTextKey = "Reports.Col.LastSaleDate", Type = RptColType.Date, Width = 110 },
        },
        Filters = SalRptUtil.DateAndSalesFilters()
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var (from, to) = SalRptUtil.Dates(filters);
        var raw = await RptQuery.SalesByPartyAsync(from, to, SalRptUtil.SalFltFrom(filters), ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        var total = rows.Sum(r => RptWinUtil.Dec(r.GetValueOrDefault("Actual")));
        foreach (var row in rows)
            if (row is Dictionary<string, object?> mutable)
                mutable["SharePct"] = total != 0
                    ? RptWinUtil.Dec(row.GetValueOrDefault("Actual")) / Math.Abs(total) * 100m
                    : null;
        return new RptData { Columns = def.Columns, Rows = rows, Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "PartyName") };
    }
}

/// <summary>Net posted sales grouped by warehouse.</summary>
public sealed class SalByWhWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Sales.ByWarehouse",
        TitleTextKey = "Reports.SalesByWarehouse",
        Columns = new RptCol[]
        {
            new() { Key = "WarehouseCode", HeaderTextKey = "Reports.Col.Warehouse", Type = RptColType.Text, Width = 110 },
            new() { Key = "WarehouseName", HeaderTextKey = "Reports.Col.Name", Type = RptColType.Text, Width = 220 },
            new() { Key = "DocCount", HeaderTextKey = "Reports.Col.DocCount", Type = RptColType.WholeNumber, Width = 100 },
            new() { Key = "Subtotal", HeaderTextKey = "Reports.Col.Subtotal", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Tax", HeaderTextKey = "Reports.Col.Tax", Type = RptColType.Money, Width = 110, Format = "N2" },
            new() { Key = "Total", HeaderTextKey = "Reports.Col.Total", Type = RptColType.Money, Width = 140, Format = "N2" },
        },
        Filters = SalRptUtil.DateAndSalesFilters()
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var (from, to) = SalRptUtil.Dates(filters);
        var raw = await RptQuery.SalesByWarehouseAsync(from, to, SalRptUtil.SalFltFrom(filters), ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData { Columns = def.Columns, Rows = rows, Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "WarehouseName") };
    }
}

/// <summary>Posted sales returns with their recorded reasons.</summary>
public sealed class SalReturnsWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Sales.Returns",
        TitleTextKey = "Reports.SalesReturns",
        Columns = new RptCol[]
        {
            new() { Key = "DocDate", HeaderTextKey = "Reports.Col.Date", Type = RptColType.Date, Width = 100 },
            new() { Key = "DocNo", HeaderTextKey = "Reports.Col.DocNo", Type = RptColType.Text, Width = 120 },
            new() { Key = "PartyCode", HeaderTextKey = "Reports.Col.PartyCode", Type = RptColType.Text, Width = 100 },
            new() { Key = "PartyName", HeaderTextKey = "Reports.Col.PartyName", Type = RptColType.Text, Width = 200 },
            new() { Key = "ReasonName", HeaderTextKey = "Reports.Col.Reason", Type = RptColType.Text, Width = 180 },
            new() { Key = "Subtotal", HeaderTextKey = "Reports.Col.Subtotal", Type = RptColType.Money, Width = 120, Format = "N2" },
            new() { Key = "Tax", HeaderTextKey = "Reports.Col.Tax", Type = RptColType.Money, Width = 100, Format = "N2" },
            new() { Key = "Total", HeaderTextKey = "Reports.Col.Total", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Currency", HeaderTextKey = "Reports.Col.Currency", Type = RptColType.Text, Width = 70 },
        },
        Filters = SalRptUtil.DateAndSalesFilters()
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var (from, to) = SalRptUtil.Dates(filters);
        var raw = await RptQuery.SalesReturnsAsync(from, to, SalRptUtil.SalFltFrom(filters), ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData { Columns = def.Columns, Rows = rows, Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "PartyName") };
    }
}

/// <summary>Contract fulfillment: contracted vs delivered vs invoiced value.</summary>
public sealed class ContractFulWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Sales.ContractFulfillment",
        TitleTextKey = "Reports.ContractFulfillment",
        Columns = new RptCol[]
        {
            new() { Key = "ContractNo", HeaderTextKey = "Reports.Col.ContractNo", Type = RptColType.Text, Width = 120 },
            new() { Key = "PartyName", HeaderTextKey = "Reports.Col.PartyName", Type = RptColType.Text, Width = 200 },
            new() { Key = "Status", HeaderTextKey = "Reports.Col.Status", Type = RptColType.Text, Width = 100 },
            new() { Key = "StartDate", HeaderTextKey = "Reports.Col.StartDate", Type = RptColType.Date, Width = 100 },
            new() { Key = "EndDate", HeaderTextKey = "Reports.Col.EndDate", Type = RptColType.Date, Width = 100 },
            new() { Key = "ContractedValue", HeaderTextKey = "Reports.Col.ContractedValue", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "DeliveredValue", HeaderTextKey = "Reports.Col.DeliveredValue", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "InvoicedValue", HeaderTextKey = "Reports.Col.InvoicedValue", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "RemainingValue", HeaderTextKey = "Reports.Col.Remaining", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "FulfillmentPct", HeaderTextKey = "Reports.Col.FulfillmentPct", Type = RptColType.Percent, Width = 110 },
        },
        Filters = SalRptUtil.DateFilters().Concat(SalRptUtil.ContractFilters()).ToArray()
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var (from, to) = SalRptUtil.Dates(filters);
        var raw = await RptQuery.ContractFulfillmentAsync(from, to, SalRptUtil.SalFltFrom(filters), ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData { Columns = def.Columns, Rows = rows, Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "PartyName", "FulfillmentPct") };
    }
}

/// <summary>Customers created in the period.</summary>
public sealed class NewCustWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Sales.NewCustomers",
        TitleTextKey = "Reports.NewCustomers",
        Columns = new RptCol[]
        {
            new() { Key = "PartyCode", HeaderTextKey = "Reports.Col.PartyCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "PartyName", HeaderTextKey = "Reports.Col.PartyName", Type = RptColType.Text, Width = 240 },
            new() { Key = "CreatedDate", HeaderTextKey = "Reports.Col.Date", Type = RptColType.Date, Width = 110 },
            new() { Key = "CreatedBy", HeaderTextKey = "Reports.Col.User", Type = RptColType.Text, Width = 140 },
        },
        Filters = SalRptUtil.DateFilters()
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var (from, to) = SalRptUtil.Dates(filters);
        var raw = await RptQuery.NewCustomersAsync(from, to, ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData { Columns = def.Columns, Rows = rows };
    }
}

/// <summary>Net posted sales grouped by items group (S2-R1).</summary>
public sealed class SalByGroupWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Sales.ByGroup",
        TitleTextKey = "Reports.SalesByGroup",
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
        Filters = SalRptUtil.DateAndSalesFilters()
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var (from, to) = SalRptUtil.Dates(filters);
        var raw = await RptQuery.SalesByGroupAsync(from, to, SalRptUtil.SalFltFrom(filters), ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData { Columns = def.Columns, Rows = rows, Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "GroupName") };
    }
}

/// <summary>Net posted sales grouped by item (P1 sales gap).</summary>
public sealed class SalByMatWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Sales.ByItem",
        TitleTextKey = "Reports.SalesByItem",
        Columns = new RptCol[]
        {
            new() { Key = "ItemCode", HeaderTextKey = "Reports.Col.ItemCode", Type = RptColType.Text, Width = 115 },
            new() { Key = "ItemName", HeaderTextKey = "Reports.Col.ItemName", Type = RptColType.Text, Width = 220 },
            new() { Key = "Unit", HeaderTextKey = "Reports.Col.Unit", Type = RptColType.Text, Width = 70 },
            new() { Key = "DocCount", HeaderTextKey = "Reports.Col.DocCount", Type = RptColType.WholeNumber, Width = 90 },
            new() { Key = "CustomerCount", HeaderTextKey = "Reports.Col.CustomerCount", Type = RptColType.WholeNumber, Width = 95 },
            new() { Key = "Qty", HeaderTextKey = "Reports.Col.Qty", Type = RptColType.FractionalNumber, Width = 105, Format = "N3" },
            new() { Key = "AvgPrice", HeaderTextKey = "Reports.Col.AvgPrice", Type = RptColType.Money, Width = 115, Format = "N2" },
            new() { Key = "Subtotal", HeaderTextKey = "Reports.Col.Subtotal", Type = RptColType.Money, Width = 125, Format = "N2" },
            new() { Key = "Tax", HeaderTextKey = "Reports.Col.Tax", Type = RptColType.Money, Width = 105, Format = "N2" },
            new() { Key = "Total", HeaderTextKey = "Reports.Col.Total", Type = RptColType.Money, Width = 135, Format = "N2" },
            new() { Key = "LastDate", HeaderTextKey = "Reports.Col.LastSaleDate", Type = RptColType.Date, Width = 110 },
        },
        Filters = SalRptUtil.DateAndSalesFilters()
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var (from, to) = SalRptUtil.Dates(filters);
        var raw = await RptQuery.SalesByItemAsync(from, to, SalRptUtil.SalFltFrom(filters), ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData { Columns = def.Columns, Rows = rows, Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "ItemName", "AvgPrice") };
    }
}

/// <summary>Price and discount analysis by item (spec: pricing).</summary>
public sealed class SalPricingWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Sales.Pricing",
        TitleTextKey = "Reports.SalesPricing",
        Columns = new RptCol[]
        {
            new() { Key = "ItemCode", HeaderTextKey = "Reports.Col.ItemCode", Type = RptColType.Text, Width = 115 },
            new() { Key = "ItemName", HeaderTextKey = "Reports.Col.ItemName", Type = RptColType.Text, Width = 220 },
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
        Filters = SalRptUtil.DateAndSalesFilters()
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var (from, to) = SalRptUtil.Dates(filters);
        var raw = await RptQuery.SalesPricingAsync(from, to, SalRptUtil.SalFltFrom(filters), ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData { Columns = def.Columns, Rows = rows, Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "ItemName", "DiscountPct", "AvgPrice", "MinPrice", "MaxPrice") };
    }
}

/// <summary>Open/pending/overdue sales orders (spec: orders).</summary>
public sealed class SalOrdersWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Sales.OrdersOpen",
        TitleTextKey = "Reports.SalesOrdersOpen",
        Columns = new RptCol[]
        {
            new() { Key = "DocDate", HeaderTextKey = "Reports.Col.Date", Type = RptColType.Date, Width = 100 },
            new() { Key = "DocNo", HeaderTextKey = "Reports.Col.DocNo", Type = RptColType.Text, Width = 115 },
            new() { Key = "PartyCode", HeaderTextKey = "Reports.Col.PartyCode", Type = RptColType.Text, Width = 100 },
            new() { Key = "PartyName", HeaderTextKey = "Reports.Col.PartyName", Type = RptColType.Text, Width = 200 },
            new() { Key = "DeliveryDate", HeaderTextKey = "Reports.Col.DeliveryDate", Type = RptColType.Date, Width = 110 },
            new() { Key = "Status", HeaderTextKey = "Reports.Col.Status", Type = RptColType.Text, Width = 90 },
            new() { Key = "OrderedQty", HeaderTextKey = "Reports.Col.OrderedQty", Type = RptColType.FractionalNumber, Width = 105, Format = "N3" },
            new() { Key = "DeliveredQty", HeaderTextKey = "Reports.Col.DeliveredQty", Type = RptColType.FractionalNumber, Width = 105, Format = "N3" },
            new() { Key = "RemainingQty", HeaderTextKey = "Reports.Col.RemainingQty", Type = RptColType.FractionalNumber, Width = 105, Format = "N3" },
            new() { Key = "OrderedValue", HeaderTextKey = "Reports.Col.OrderedValue", Type = RptColType.Money, Width = 125, Format = "N2" },
            new() { Key = "RemainingValue", HeaderTextKey = "Reports.Col.RemainingValue", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Currency", HeaderTextKey = "Reports.Col.Currency", Type = RptColType.Text, Width = 70 },
        },
        Filters = SalRptUtil.DateFilters()
            .Concat(new[] { SalRptUtil.StateFilter(overdue: true) })
            .Concat(SalRptUtil.SalesFilters()).ToArray()
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var (from, to) = SalRptUtil.Dates(filters);
        var raw = await RptQuery.SalesOrdersOpenAsync(from, to, filters.GetString("State"), SalRptUtil.SalFltFrom(filters), ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData { Columns = def.Columns, Rows = rows, Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "PartyName") };
    }
}

/// <summary>Delivered vs invoiced, uninvoiced remainder (spec: deliveries).</summary>
public sealed class SalDeliveriesWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Sales.DeliveriesOpen",
        TitleTextKey = "Reports.SalesDeliveriesOpen",
        Columns = new RptCol[]
        {
            new() { Key = "DocDate", HeaderTextKey = "Reports.Col.Date", Type = RptColType.Date, Width = 100 },
            new() { Key = "DocNo", HeaderTextKey = "Reports.Col.DocNo", Type = RptColType.Text, Width = 115 },
            new() { Key = "PartyCode", HeaderTextKey = "Reports.Col.PartyCode", Type = RptColType.Text, Width = 100 },
            new() { Key = "PartyName", HeaderTextKey = "Reports.Col.PartyName", Type = RptColType.Text, Width = 200 },
            new() { Key = "Status", HeaderTextKey = "Reports.Col.Status", Type = RptColType.Text, Width = 90 },
            new() { Key = "DeliveredQty", HeaderTextKey = "Reports.Col.DeliveredQty", Type = RptColType.FractionalNumber, Width = 105, Format = "N3" },
            new() { Key = "DeliveredValue", HeaderTextKey = "Reports.Col.DeliveredValue", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "InvoicedValue", HeaderTextKey = "Reports.Col.InvoicedValue", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "RemainingValue", HeaderTextKey = "Reports.Col.RemainingValue", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Currency", HeaderTextKey = "Reports.Col.Currency", Type = RptColType.Text, Width = 70 },
        },
        Filters = SalRptUtil.DateFilters()
            .Concat(new[] { SalRptUtil.StateFilter(overdue: false) })
            .Concat(SalRptUtil.SalesFilters()).ToArray()
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var (from, to) = SalRptUtil.Dates(filters);
        var raw = await RptQuery.SalesDeliveriesOpenAsync(from, to, filters.GetString("State"), SalRptUtil.SalFltFrom(filters), ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData { Columns = def.Columns, Rows = rows, Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "PartyName") };
    }
}

/// <summary>Receipts and outstanding balances (spec: collections).</summary>
public sealed class CustCollectionsWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Sales.Collections",
        TitleTextKey = "Reports.CustomerCollections",
        Columns = new RptCol[]
        {
            new() { Key = "PartyCode", HeaderTextKey = "Reports.Col.PartyCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "PartyName", HeaderTextKey = "Reports.Col.PartyName", Type = RptColType.Text, Width = 230 },
            new() { Key = "Invoiced", HeaderTextKey = "Reports.Col.Invoiced", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Collected", HeaderTextKey = "Reports.Col.Collected", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Balance", HeaderTextKey = "Reports.Col.Balance", Type = RptColType.Money, Width = 140, Format = "N2" },
            new() { Key = "CollectionPct", HeaderTextKey = "Reports.Col.CollectionPct", Type = RptColType.Percent, Width = 110 },
        },
        // Ledger rows carry customer + currency only; offering rep /
        // warehouse / item here would be a decorative filter.
        Filters = SalRptUtil.DateFilters().Concat(new RptFlt[]
        {
            new() { Key = "Customer", LabelTextKey = "Reports.Filter.Customer", Kind = RptFltKind.Customer },
            new() { Key = "Currency", LabelTextKey = "Reports.Filter.Currency", Kind = RptFltKind.Currency },
        }).ToArray()
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var (from, to) = SalRptUtil.Dates(filters);
        var raw = await RptQuery.CustomerCollectionsAsync(from, to, SalRptUtil.SalFltFrom(filters), ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData { Columns = def.Columns, Rows = rows, Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "PartyName", "CollectionPct") };
    }
}

/// <summary>Statistics (Reports tab): one summary table over the
/// posted sales/purchase period aggregates and party balances for
/// the chosen period — not an alias of the trial balance.</summary>
public sealed class StatisticsWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Reports.Statistics",
        TitleTextKey = "Reports.Statistics",
        Columns = new RptCol[]
        {
            new() { Key = "Section", HeaderTextKey = "Reports.Col.Section", Type = RptColType.Text, Width = 220 },
            new() { Key = "Period", HeaderTextKey = "Reports.Col.Period", Type = RptColType.Text, Width = 120 },
            new() { Key = "DocCount", HeaderTextKey = "Reports.Col.DocCount", Type = RptColType.WholeNumber, Width = 100 },
            new() { Key = "Invoiced", HeaderTextKey = "Reports.Col.Invoiced", Type = RptColType.Money, Width = 140, Format = "N2" },
            new() { Key = "Returns", HeaderTextKey = "Reports.Col.Returns", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Net", HeaderTextKey = "Reports.Col.Net", Type = RptColType.Money, Width = 140, Format = "N2" },
        },
        Filters = SalRptUtil.DateFilters()
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var (from, to) = SalRptUtil.Dates(filters);
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        void Add(string sectionKey, IReadOnlyList<IReadOnlyDictionary<string, object?>> raw)
        {
            foreach (var r in raw)
                rows.Add(new Dictionary<string, object?>
                {
                    ["Section"] = T(sectionKey),
                    ["Period"] = Convert.ToString(r.GetValueOrDefault("Period"), CultureInfo.InvariantCulture) ?? string.Empty,
                    ["DocCount"] = RptWinUtil.Dec(r.GetValueOrDefault("DocCount")),
                    ["Invoiced"] = RptWinUtil.Dec(r.GetValueOrDefault("Invoiced")),
                    ["Returns"] = RptWinUtil.Dec(r.GetValueOrDefault("Returns")),
                    ["Net"] = RptWinUtil.Dec(r.GetValueOrDefault("Net")),
                });
        }
        Add("Reports.SalesByPeriod", await RptQuery.SalesByPeriodAsync(from, to, "Month", ct));
        Add("Reports.PurchasesByPeriod", await RptQuery.PurchasesByPeriodAsync(from, to, "Month", ct));
        var customers = await RptQuery.CustomerBalancesAsync(ct);
        var suppliers = await RptQuery.SupplierBalancesAsync(ct);
        rows.Add(new Dictionary<string, object?>
        {
            ["Section"] = T("Customers.CustomerBalance"), ["Period"] = string.Empty,
            ["DocCount"] = (decimal)customers.Count,
            ["Net"] = customers.Sum(r => RptWinUtil.Dec(r.GetValueOrDefault("Balance"))),
        });
        rows.Add(new Dictionary<string, object?>
        {
            ["Section"] = T("Reports.SupplierBalances"), ["Period"] = string.Empty,
            ["DocCount"] = (decimal)suppliers.Count,
            ["Net"] = suppliers.Sum(r => RptWinUtil.Dec(r.GetValueOrDefault("Balance"))),
        });
        return new RptData { Columns = BuildDefinition().Columns, Rows = rows };
    }
}
