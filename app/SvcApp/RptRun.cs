using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShouTech.App.Reporting;

namespace ShouTech.App.Services;

/// <summary>
/// Headless report-source runner shared by the custom-report designer
/// and scheduled reports. One registry, one execution path: a source
/// that runs in the designer runs identically on a schedule.
/// </summary>
public static class RptRun
{
    public static readonly string[] SourceKeys =
    {
        "TrialBalance", "BalanceSheet", "IncomeStatement", "JournalList",
        "CashJournal", "CashPosition", "CustomerBalances", "SupplierBalances",
        "CustomerAging", "SupplierAging", "SalesInvoices", "PurchaseInvoices",
        "SalesByParty", "SalesByWarehouse", "SalesByGroup", "SalesReturns",
        "InvoiceProfits", "ItemProfitability", "StockBalances", "Shortages",
        "NegativeStock", "ExpiredItems", "BatchBalances", "PosCash",
        "CostCenter", "CollectionRates", "CustomerDue", "BudgetVariance",
        // P1 purchase catalog + sales-by-item: same registry, so the
        // custom-report designer and scheduled reports run them too.
        "PurchasesBySupplier", "PurchasesByItem", "PurchasesByPeriod",
        "PurchasesByWarehouse", "PurchasesByGroup", "PurchaseReturns",
        "SalesByItem", "GrniClosings",
        // Catalog completion: the remaining 17-class sales
        // reports + purchase mirror, same registry/execution path.
        "SalesByPeriod", "SalesByRep", "SalesRepCollections",
        "ContractFulfillment", "PosPerformance", "SalesPricing",
        "SalesOrdersOpen", "SalesDeliveriesOpen", "CustomerCollections",
        "PurchasePricing", "PurchaseOrdersOpen", "SupplierPayments",
        "InstallmentSchedule"
    };

    public static bool IsSource(string? key)
        => key is not null && SourceKeys.Contains(key, StringComparer.OrdinalIgnoreCase);

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>?> ExecuteAsync(
        string dataSourceKey, DateTime from, DateTime to, CancellationToken ct)
    {
        return dataSourceKey switch
        {
            "TrialBalance" => await RptQuery.TrialBalanceAsync(from, to, ct),
            "BalanceSheet" => await RptQuery.BalanceSheetAsync(to, ct),
            "IncomeStatement" => await RptQuery.IncomeStatementAsync(from, to, ct),
            "JournalList" => await RptQuery.JournalListAsync(from, to, ct),
            "CashJournal" => await RptQuery.CashJournalAsync(from, to, ct),
            "CashPosition" => await RptQuery.CashPositionAsync(to, ct),
            "CustomerBalances" => await RptQuery.CustomerBalancesAsync(ct),
            "SupplierBalances" => await RptQuery.SupplierBalancesAsync(ct),
            "CustomerAging" => await RptQuery.PartyAgingAsync(true, ct),
            "SupplierAging" => await RptQuery.PartyAgingAsync(false, ct),
            "SalesInvoices" => await RptQuery.SalesInvoiceListAsync(from, to, ct),
            "PurchaseInvoices" => await RptQuery.PurchaseInvoiceListAsync(from, to, ct),
            "SalesByParty" => await RptQuery.SalesByPartyAsync(from, to, ct),
            "SalesByWarehouse" => await RptQuery.SalesByWarehouseAsync(from, to, ct),
            "SalesByGroup" => await RptQuery.SalesByGroupAsync(from, to, ct),
            "SalesReturns" => await RptQuery.SalesReturnsAsync(from, to, ct),
            "InvoiceProfits" => await RptQuery.InvoiceProfitsAsync(from, to, ct),
            "ItemProfitability" => await RptQuery.ItemProfitabilityAsync(from, to, ct),
            "StockBalances" => await RptQuery.StockBalancesAsync(null, null, null, null, ct),
            "Shortages" => await RptQuery.ShortagesAsync(null, null, null, ct),
            "NegativeStock" => await RptQuery.NegativeStockAsync(ct),
            "ExpiredItems" => await RptQuery.ExpiredItemsAsync(ct),
            "BatchBalances" => await RptQuery.BatchBalancesAsync(ct),
            "PosCash" => await RptQuery.PosCashReportAsync(from, to, ct),
            "CostCenter" => await RptQuery.CostCenterReportAsync(from, to, ct),
            "CollectionRates" => await RptQuery.CollectionRatesAsync(ct),
            "CustomerDue" => await RptQuery.CustomerDueAsync(ct),
            "BudgetVariance" => await RptQuery.BudgetVarianceAsync(ct),
            "PurchasesBySupplier" => await RptQuery.PurchasesBySupplierAsync(from, to, ct),
            "PurchasesByItem" => await RptQuery.PurchasesByItemAsync(from, to, ct),
            "PurchasesByPeriod" => await RptQuery.PurchasesByPeriodAsync(from, to, "Month", ct),
            "PurchasesByWarehouse" => await RptQuery.PurchasesByWarehouseAsync(from, to, ct),
            "PurchasesByGroup" => await RptQuery.PurchasesByGroupAsync(from, to, ct),
            "PurchaseReturns" => await RptQuery.PurchaseReturnsAsync(from, to, ct),
            "SalesByItem" => await RptQuery.SalesByItemAsync(from, to, ct),
            "GrniClosings" => await GrniClose.ListAsync(from, to, ct),
            "SalesByPeriod" => await RptQuery.SalesByPeriodAsync(from, to, "Month", ct),
            "SalesByRep" => await RptQuery.SalesRepMovementAsync(from, to, ct),
            "SalesRepCollections" => await RptQuery.SalesRepCollectionsAsync(from, to, ct),
            "ContractFulfillment" => await RptQuery.ContractFulfillmentAsync(from, to, ct),
            "PosPerformance" => await RptQuery.PosPerformanceAsync(from, to, null, null, ct),
            "SalesPricing" => await RptQuery.SalesPricingAsync(from, to, ct),
            "SalesOrdersOpen" => await RptQuery.SalesOrdersOpenAsync(from, to, "Open", null, ct),
            "SalesDeliveriesOpen" => await RptQuery.SalesDeliveriesOpenAsync(from, to, "Open", null, ct),
            "CustomerCollections" => await RptQuery.CustomerCollectionsAsync(from, to, ct),
            "PurchasePricing" => await RptQuery.PurchasePricingAsync(from, to, ct),
            "PurchaseOrdersOpen" => await RptQuery.PurchaseOrdersOpenAsync(from, to, "Open", null, ct),
            "SupplierPayments" => await RptQuery.SupplierPaymentsAsync(from, to, ct),
            "InstallmentSchedule" => await RptQuery.InstallmentsAsync(from, to, ct),
            _ => null
        };
    }

    /// <summary>Builds an export model from raw source rows, inferring
    /// column types from the values actually returned.</summary>
    public static XptServ.ExportModel BuildModel(
        string sourceKey, string title, string companyName, string generatedBy,
        string filterSummary, IReadOnlyList<IReadOnlyDictionary<string, object?>> rows,
        bool rtl, Func<string, string> translate)
    {
        var keys = rows.Count > 0
            ? rows[0].Keys.ToList()
            : new List<string> { "Value" };
        var columns = keys.Select(key => new RptCol
        {
            Key = key,
            HeaderTextKey = key,
            Type = InferType(rows, key),
            Width = 140
        }).ToList();
        return new XptServ.ExportModel
        {
            ReportKey = sourceKey,
            Title = title,
            CompanyName = companyName,
            GeneratedBy = generatedBy,
            FilterSummary = filterSummary,
            Columns = columns,
            Rows = rows,
            Rtl = rtl,
            Translate = translate,
            FileName = sourceKey
        };
    }

    private static RptColType InferType(
        IReadOnlyList<IReadOnlyDictionary<string, object?>> rows, string key)
    {
        foreach (var row in rows)
        {
            if (!row.TryGetValue(key, out var value) || value is null) continue;
            return value switch
            {
                DateTime => RptColType.Date,
                bool => RptColType.Boolean,
                decimal or double or float => RptColType.FractionalNumber,
                int or long or short or byte => RptColType.WholeNumber,
                _ => RptColType.Text
            };
        }
        return RptColType.Text;
    }
}
