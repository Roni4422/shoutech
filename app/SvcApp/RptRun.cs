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
        "TrialBalance", "BalanceSheet", "IncomeStatement", "JournalList", "GL.CLASSIFIED_TRIAL_BALANCE",
        "GL.TRIAL_BALANCE", "GL.STATEMENT_OF_FINANCIAL_POSITION", "GL.PROFIT_OR_LOSS",
        "GL.CASH_FLOW", "GL.CHANGES_IN_EQUITY", "GL.FISCAL_CLOSING", "GL.PROFIT_OR_LOSS_SUMMARY",
        "CashJournal", "BankJournal", "CashPosition", "CustomerBalances", "SupplierBalances",
        "CustomerAging", "SupplierAging", "SalesInvoices", "PurchaseInvoices",
        "SalesByParty", "SalesByWarehouse", "SalesByGroup", "SalesReturns", "AccountingClassifiedVouchers",
        "InvoiceProfits", "ItemProfitability", "StockBalances", "Shortages",
        "NegativeStock", "ExpiredMaterials", "BatchBalances", "PosCash",
        "CostCenter", "CollectionRates", "CustomerDue", "BudgetVariance"
    };

    public static bool IsSource(string? key)
        => key is not null && SourceKeys.Contains(key, StringComparer.OrdinalIgnoreCase);

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>?> ExecuteAsync(
        string dataSourceKey, DateTime from, DateTime to, CancellationToken ct)
    {
        return dataSourceKey switch
        {
            "TrialBalance" or "GL.TRIAL_BALANCE" => await RptQuery.TrialBalanceAsync(from, to, ct),
            "GL.CLASSIFIED_TRIAL_BALANCE" => await RptQuery.ClassifiedTrialBalanceAsync(from, to, ct),
            "BalanceSheet" or "GL.STATEMENT_OF_FINANCIAL_POSITION" => await RptQuery.BalanceSheetAsync(to, ct),
            "IncomeStatement" or "GL.PROFIT_OR_LOSS" => await RptQuery.IncomeStatementAsync(from, to, ct),
            "GL.PROFIT_OR_LOSS_SUMMARY" => await RptQuery.IncomeStatementSummaryAsync(from, to, ct),
            "GL.CASH_FLOW" => await RptQuery.CashFlowSectionsAsync(from, to, ct),
            "GL.CHANGES_IN_EQUITY" => await RptQuery.ChangesInEquityAsync(from, to, ct),
            "GL.FISCAL_CLOSING" => await RptQuery.ClosingAccountsAsync(ct),
            "JournalList" => await RptQuery.JournalListAsync(from, to, ct),
            "CashJournal" => await RptQuery.CashJournalAsync(from, to, ct),
            "BankJournal" => await RptQuery.BankJournalAsync(from, to, ct),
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
            "AccountingClassifiedVouchers" => await RptQuery.AccountingClassifiedVouchersAsync(from, to, null, ct),
            "InvoiceProfits" => await RptQuery.InvoiceProfitsAsync(from, to, ct),
            "ItemProfitability" => await RptQuery.ItemProfitabilityAsync(from, to, ct),
            "StockBalances" => await RptQuery.StockBalancesAsync(null, null, null, null, ct),
            "Shortages" => await RptQuery.ShortagesAsync(null, null, null, ct),
            "NegativeStock" => await RptQuery.NegativeStockAsync(ct),
            "ExpiredMaterials" => await RptQuery.ExpiredMaterialsAsync(ct),
            "BatchBalances" => await RptQuery.BatchBalancesAsync(ct),
            "PosCash" => await RptQuery.PosCashReportAsync(from, to, ct),
            "CostCenter" => await RptQuery.CostCenterReportAsync(from, to, ct),
            "CollectionRates" => await RptQuery.CollectionRatesAsync(ct),
            "CustomerDue" => await RptQuery.CustomerDueAsync(ct),
            "BudgetVariance" => await RptQuery.BudgetVarianceAsync(ct),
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
