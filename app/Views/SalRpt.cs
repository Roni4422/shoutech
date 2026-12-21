using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShouTech.App.Reporting;
using ShouTech.App.Services;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Views;
using ShouTech.Domain;
using ShouTech.Domain.Entities;

namespace ShouTech.App.Views.Reports;

// Sales report catalog completion (sales spec section 13): the five
// categories that had no window at the formula-upgrade base. Every
// window reads posted documents through RptQuery and totals reconcile
// across the set (period net == by-customer == by-warehouse).

internal static class SalRptUtil
{
    public static RptFlt[] DateFilters() => new RptFlt[]
    {
        new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(DateTime.Today.Year, 1, 1) },
        new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = DateTime.Today },
    };

    public static (DateTime From, DateTime To) Dates(RptFltValues filters)
        => (filters.GetDateOr("From", new DateTime(DateTime.Today.Year, 1, 1)),
            filters.GetDateOr("To", DateTime.Today));

    // Sales filters (S2-R1): customer / rep / cost center / currency
    // choice combos over the company masters; empty = all. No
    // project filter: sales_documents has no project column.
    public static RptFlt[] SalesFilters() => new RptFlt[]
    {
        new() { Key = "Customer", LabelTextKey = "Reports.Filter.Customer", Kind = RptFltKind.Customer },
        new() { Key = "Rep", LabelTextKey = "Reports.Filter.Rep", Kind = RptFltKind.Rep },
        new() { Key = "CostCenter", LabelTextKey = "Reports.Filter.CostCenter", Kind = RptFltKind.CostCenter },
        new() { Key = "Currency", LabelTextKey = "Reports.Filter.Currency", Kind = RptFltKind.Currency },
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
        filters.GetString("Currency"));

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
            new() { Key = "DirectCashSales", HeaderTextKey = "AccountingClassification.DirectCashSales", Type = RptColType.Money, Width = 150, Format = "N2" },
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
            new() { Key = "Customer", LabelTextKey = "Reports.Filter.Customer", Kind = RptFltKind.Customer },
            new() { Key = "Rep", LabelTextKey = "Reports.Filter.Rep", Kind = RptFltKind.Rep },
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
            new() { Key = "Actual", HeaderTextKey = "Reports.Col.Total", Type = RptColType.Money, Width = 150, Format = "N2" },
        },
        Filters = SalRptUtil.DateAndSalesFilters()
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var (from, to) = SalRptUtil.Dates(filters);
        var raw = await RptQuery.SalesByPartyAsync(from, to, SalRptUtil.SalFltFrom(filters), ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        foreach (var row in rows)
            if (string.Equals(Convert.ToString(row.GetValueOrDefault("PartyName"), CultureInfo.InvariantCulture), "Direct cash sales (non-itemized)", StringComparison.OrdinalIgnoreCase)
                && row is Dictionary<string, object?> mapped)
                mapped["PartyName"] = T("AccountingClassification.DirectCashSales");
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
        foreach (var row in rows)
            if (string.Equals(Convert.ToString(row.GetValueOrDefault("WarehouseCode"), CultureInfo.InvariantCulture), "CASHBOOK", StringComparison.OrdinalIgnoreCase)
                && row is Dictionary<string, object?> mapped)
                mapped["WarehouseName"] = T("AccountingClassification.DirectCashSales");
        return new RptData { Columns = def.Columns, Rows = rows, Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "WarehouseName") };
    }
}

/// <summary>Posted sales returns with their recorded reasons.</summary>
public sealed class SalReturnsWin : RptBase
{
    protected override Task OpenRowAsync(IReadOnlyDictionary<string, object?> row)
    {
        var sourceId = Convert.ToString(row.GetValueOrDefault("SourceId"), CultureInfo.InvariantCulture);
        if (!long.TryParse(sourceId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var documentId) ||
            documentId <= 0)
            throw new InvalidOperationException("The selected sales return does not contain a valid source identity.");

        var document = new InvoiceWin(documentId, InvDocKind.SalesReturn) { Owner = this };
        document.Show();
        return Task.CompletedTask;
    }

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

/// <summary>Net posted sales grouped by material group (S2-R1).</summary>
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
        foreach (var row in rows)
            if (string.Equals(Convert.ToString(row.GetValueOrDefault("GroupCode"), CultureInfo.InvariantCulture), "CASHBOOK", StringComparison.OrdinalIgnoreCase)
                && row is Dictionary<string, object?> mapped)
                mapped["GroupName"] = T("AccountingClassification.DirectCashSales");
        return new RptData { Columns = def.Columns, Rows = rows, Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "GroupName") };
    }
}


/// <summary>Cash-only journal: one row per posted operation touching any
/// child account of chart parent 131, regardless of how many cashboxes exist.</summary>
public class CashJournalWin : RptBase
{
    protected override async Task OpenRowAsync(IReadOnlyDictionary<string, object?> row)
    {
        var sourceType = Convert.ToString(row.GetValueOrDefault("SourceType"), CultureInfo.InvariantCulture)?.Trim() ?? string.Empty;
        var sourceId = Convert.ToString(row.GetValueOrDefault("SourceId"), CultureInfo.InvariantCulture)?.Trim() ?? string.Empty;

        var kind = sourceType.ToUpperInvariant() switch
        {
            "SAL" => InvDocKind.SalesInvoice,
            "POS" => InvDocKind.PosSale,
            "SRT" => InvDocKind.SalesReturn,
            "PUR" => InvDocKind.PurchaseInvoice,
            "PRT" => InvDocKind.PurchaseReturn,
            "ENT" => InvDocKind.StockIn,
            "EXT" => InvDocKind.StockOut,
            "TRN" => InvDocKind.StockTransfer,
            "OPN" => InvDocKind.OpeningStock,
            "CNT" => InvDocKind.InventoryCount,
            "QUO" => InvDocKind.Quotation,
            _ => (InvDocKind?)null
        };

        if (kind is InvDocKind documentKind)
        {
            if (!long.TryParse(sourceId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var documentId) || documentId <= 0)
                throw new InvalidOperationException($"The source document identity is invalid ({sourceType}).");
            var document = new InvoiceWin(documentId, documentKind) { Owner = this };
            document.Show();
            return;
        }

        if (sourceType.StartsWith("CHQ-", StringComparison.OrdinalIgnoreCase))
        {
            if (!Guid.TryParse(sourceId, out var chequeId))
                throw new InvalidOperationException("The selected cheque source identity is invalid.");

            var register = new ChqListWin { Owner = this };
            if (!await register.OpenChequeAsync(chequeId))
                throw new InvalidOperationException("The selected cheque could not be found in the active company.");
            register.Show();
            return;
        }

        if (sourceType.Equals("RCV", StringComparison.OrdinalIgnoreCase) ||
            sourceType.Equals("PAY", StringComparison.OrdinalIgnoreCase))
        {
            if (!Guid.TryParse(sourceId, out var voucherId))
                throw new InvalidOperationException("The selected receipt or payment voucher identity is invalid.");

            var voucherKind = sourceType.Equals("RCV", StringComparison.OrdinalIgnoreCase)
                ? CshKind.Receipt : CshKind.Payment;
            var voucher = AppHost.ResolveCompanyService<CshWin>(voucherKind);
            voucher.Owner = this;
            if (!await voucher.OpenVoucherAsync(voucherId))
                throw new InvalidOperationException("The selected receipt or payment voucher could not be found in the active company.");
            voucher.Show();
            return;
        }

        if (string.IsNullOrWhiteSpace(sourceType) ||
            string.Equals(sourceType, "JRN", StringComparison.OrdinalIgnoreCase))
        {
            var journalIdText = Convert.ToString(row.GetValueOrDefault("JournalEntryId"), CultureInfo.InvariantCulture);
            if (!Guid.TryParse(journalIdText, out var journalId))
                throw new InvalidOperationException("The selected row does not contain a valid journal entry identity.");

            var journal = AppHost.ResolveCompanyService<JrnWin>();
            journal.Owner = this;
            if (!await journal.OpenEntryAsync(journalId))
                throw new InvalidOperationException("The selected journal entry could not be found in the active company.");
            journal.Show();
            return;
        }

        throw new InvalidOperationException(
            $"The source type '{sourceType}' does not have a registered document opener.");
    }

    protected override void AddRowContextActions(
        System.Windows.Controls.ContextMenu menu,
        IReadOnlyDictionary<string, object?> row)
    {
        AddCopyAction(menu, row, "DocNo", T("Reports.Col.DocNo"));
        AddCopyAction(menu, row, "JournalNo", T("Reports.Col.DocNo"));
        AddCopyAction(menu, row, "Reference", T("Reports.Col.Reference"));
    }

    private static void AddCopyAction(
        System.Windows.Controls.ContextMenu menu,
        IReadOnlyDictionary<string, object?> row,
        string fieldKey,
        string fieldLabel)
    {
        if (!row.TryGetValue(fieldKey, out var value) || value is null)
            return;

        var text = Convert.ToString(value, CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(text))
            return;

        var item = new System.Windows.Controls.MenuItem
        {
            Header = $"{T("Context.Copy")} {fieldLabel}"
        };
        item.Click += (_, _) =>
        {
            try
            {
                System.Windows.Clipboard.SetText(text);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(
                    ErrorCodes.NonFatalInternalFailure,
                    ex,
                    "CashJournalWin.CopyRowValue");
            }
        };
        menu.Items.Add(item);
    }

    protected override RptDef BuildDefinition() => MoneyJournalDefinition(
        "Reports.CashJournal", "CashJournal", "Cashbox",
        "Reports.Filter.Cashbox", RptQuery.CashboxChoices());

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var (from, to) = SalRptUtil.Dates(filters);
        var def = BuildDefinition();
        var raw = await RptQuery.CashJournalAsync(from, to, ct, filters.GetString("Cashbox"));
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "Description",
                "Balance")
        };
    }

    internal static RptDef MoneyJournalDefinition(
        string titleKey, string reportKey, string accountFilterKey,
        string accountFilterLabel, IReadOnlyList<KeyValuePair<string, string>> accountChoices) => new()
    {
        ReportKey = reportKey,
        TitleTextKey = titleKey,
        Columns = new RptCol[]
        {
            new() { Key = "EntryDate", HeaderTextKey = "Reports.Col.Date", Type = RptColType.Date, Width = 100 },
            new() { Key = "DocNo", HeaderTextKey = "Reports.Col.DocNo", Type = RptColType.Text, Width = 130 },
            new() { Key = "Description", HeaderTextKey = "Reports.Col.Description", Type = RptColType.Text, Width = 190 },
            new() { Key = "Reference", HeaderTextKey = "Reports.Col.Reference", Type = RptColType.Text, Width = 110 },
            new() { Key = "MoneyAccountName", HeaderTextKey = "Reports.Col.AccountName", Type = RptColType.Text, Width = 150 },
            new() { Key = "Counterparty", HeaderTextKey = "Reports.Col.PartyName", Type = RptColType.Text, Width = 180 },
            new() { Key = "Debit", HeaderTextKey = "Reports.Col.Debit", Type = RptColType.Money, Width = 120, Format = "N2" },
            new() { Key = "Credit", HeaderTextKey = "Reports.Col.Credit", Type = RptColType.Money, Width = 120, Format = "N2" },
            new() { Key = "Balance", HeaderTextKey = "Reports.Col.Balance", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "SourceType", HeaderTextKey = "Reports.Col.DocKind", Type = RptColType.Text, Width = 100, VisibleByDefault = false },
            new() { Key = "SourceDocumentNo", HeaderTextKey = "Reports.Col.DocNo", Type = RptColType.Text, Width = 130, VisibleByDefault = false },
            new() { Key = "SourceId", HeaderTextKey = "Reports.Col.AccountCode", Type = RptColType.Text, Width = 120, VisibleByDefault = false },
            new() { Key = "JournalEntryId", HeaderTextKey = "Reports.Col.AccountCode", Type = RptColType.Text, Width = 120, VisibleByDefault = false },
            new() { Key = "JournalNo", HeaderTextKey = "Reports.Col.DocNo", Type = RptColType.Text, Width = 120, VisibleByDefault = false },
        },
        Filters = SalRptUtil.DateFilters().Concat(new RptFlt[]
        {
            new() { Key = accountFilterKey, LabelTextKey = accountFilterLabel,
                Kind = RptFltKind.Choice, Choices = accountChoices }
        }).ToArray()
    };
}

/// <summary>Bank-only journal: one row per posted operation touching any
/// child account of chart parent 132, separate from the cash journal.</summary>
public sealed class BankJournalWin : CashJournalWin
{
    protected override RptDef BuildDefinition()
        => CashJournalWin.MoneyJournalDefinition("Reports.BankJournal", "BankJournal",
            "BankAccount", "Reports.Filter.BankAccount", RptQuery.BankAccountChoices());

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var (from, to) = SalRptUtil.Dates(filters);
        var def = BuildDefinition();
        var raw = await RptQuery.BankJournalAsync(from, to, ct, filters.GetString("BankAccount"));
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "Description",
                "Balance")
        };
    }
}

/// <summary>Source-aware classification register for receipt, payment and manual journal vouchers.</summary>
public sealed class AccountingClassifiedVouchersWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Accounting.ClassifiedVouchers",
        TitleTextKey = "AccountingClassification.ReportTitle",
        Columns = new RptCol[]
        {
            new() { Key = "DocDate", HeaderTextKey = "Reports.Col.Date", Type = RptColType.Date, Width = 100 },
            new() { Key = "DocNo", HeaderTextKey = "Reports.Col.DocNo", Type = RptColType.Text, Width = 115 },
            new() { Key = "SourceType", HeaderTextKey = "AccountingClassification.SourceType", Type = RptColType.Text, Width = 80 },
            new() { Key = "Description", HeaderTextKey = "Reports.Col.Description", Type = RptColType.Text, Width = 220 },
            new() { Key = "Nature", HeaderTextKey = "AccountingClassification.Nature", Type = RptColType.Text, Width = 150 },
            new() { Key = "ReportClass", HeaderTextKey = "AccountingClassification.ReportClass", Type = RptColType.Text, Width = 130 },
            new() { Key = "Amount", HeaderTextKey = "AccountingClassification.VoucherAmount", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "BaseAmount", HeaderTextKey = "AccountingClassification.BaseAmount", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Currency", HeaderTextKey = "Reports.Col.Currency", Type = RptColType.Text, Width = 75 },
            new() { Key = "SettlementSourceNumber", HeaderTextKey = "AccountingClassification.SettlementSource", Type = RptColType.Text, Width = 130 }
        },
        Filters = new RptFlt[]
        {
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(DateTime.Today.Year, 1, 1) },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = DateTime.Today },
            new()
            {
                Key = "Class", LabelTextKey = "AccountingClassification.ReportClass", Kind = RptFltKind.Choice,
                DefaultValue = "",
                Choices = new[]
                {
                    new KeyValuePair<string, string>("", "Common.All"),
                    new KeyValuePair<string, string>("Sales", "AccountingClassification.Sales"),
                    new KeyValuePair<string, string>("Purchases", "AccountingClassification.Purchases"),
                    new KeyValuePair<string, string>("OtherIncome", "AccountingClassification.OtherIncome"),
                    new KeyValuePair<string, string>("OtherExpenses", "AccountingClassification.OtherExpense"),
                    new KeyValuePair<string, string>("InterestIncome", "AccountingClassification.InterestIncome"),
                    new KeyValuePair<string, string>("ForeignExchangeGain", "AccountingClassification.ForeignExchangeGain"),
                    new KeyValuePair<string, string>("ForeignExchangeLoss", "AccountingClassification.ForeignExchangeLoss"),
                    new KeyValuePair<string, string>("Settlement", "AccountingClassification.Settlement"),
                    new KeyValuePair<string, string>("Adjustment", "AccountingClassification.Adjustment"),
                    new KeyValuePair<string, string>("BalanceSheetOnly", "AccountingClassification.InternalTransfer"),
                    new KeyValuePair<string, string>("Unclassified", "AccountingClassification.Unclassified")
                }
            }
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var from = filters.GetDateOr("From", new DateTime(DateTime.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", DateTime.Today);
        var raw = await RptQuery.AccountingClassifiedVouchersAsync(from, to, filters.GetString("Class"), ct);
        var definition = BuildDefinition();
        var rows = RptWinUtil.Map(raw, definition.Columns);
        foreach (var row in rows)
        {
            if (row is not Dictionary<string, object?> mapped)
                continue;
            mapped["Nature"] = T(NatureKey(Convert.ToString(mapped.GetValueOrDefault("Nature"), CultureInfo.InvariantCulture)));
            mapped["ReportClass"] = T(ReportClassKey(Convert.ToString(mapped.GetValueOrDefault("ReportClass"), CultureInfo.InvariantCulture)));
        }
        return new RptData
        {
            Columns = definition.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, definition.Columns, T("Reports.Totals"), "DocNo")
        };

        static string NatureKey(string? value) => value switch
        {
            "Sale" => "AccountingClassification.Sale",
            "Purchase" => "AccountingClassification.Purchase",
            "CustomerSettlement" => "AccountingClassification.CustomerSettlement",
            "SupplierSettlement" => "AccountingClassification.SupplierSettlement",
            "OtherIncome" => "AccountingClassification.OtherIncome",
            "OtherExpense" => "AccountingClassification.OtherExpense",
            "InterestIncome" => "AccountingClassification.InterestIncome",
            "ForeignExchangeGain" => "AccountingClassification.ForeignExchangeGain",
            "ForeignExchangeLoss" => "AccountingClassification.ForeignExchangeLoss",
            "AssetAcquisition" => "AccountingClassification.AssetAcquisition",
            "AssetDisposal" => "AccountingClassification.AssetDisposal",
            "Depreciation" => "AccountingClassification.Depreciation",
            "InternalTransfer" => "AccountingClassification.InternalTransfer",
            "Adjustment" => "AccountingClassification.Adjustment",
            "Unclassified" => "AccountingClassification.Unclassified",
            _ => "AccountingClassification.Nature"
        };

        static string ReportClassKey(string? value) => value switch
        {
            "Sales" => "AccountingClassification.Sales",
            "Purchases" => "AccountingClassification.Purchases",
            "OtherIncome" => "AccountingClassification.OtherIncome",
            "OtherExpenses" => "AccountingClassification.OtherExpense",
            "InterestIncome" => "AccountingClassification.InterestIncome",
            "ForeignExchangeGain" => "AccountingClassification.ForeignExchangeGain",
            "ForeignExchangeLoss" => "AccountingClassification.ForeignExchangeLoss",
            "FixedAssetAcquisition" => "AccountingClassification.AssetAcquisition",
            "FixedAssetDisposal" => "AccountingClassification.AssetDisposal",
            "Depreciation" => "AccountingClassification.Depreciation",
            "Settlement" => "AccountingClassification.Settlement",
            "BalanceSheetOnly" => "AccountingClassification.InternalTransfer",
            "Adjustment" => "AccountingClassification.Adjustment",
            "Unclassified" => "AccountingClassification.Unclassified",
            _ => "AccountingClassification.ReportClass"
        };
    }

    protected override async Task OpenRowAsync(IReadOnlyDictionary<string, object?> row)
    {
        var sourceType = Convert.ToString(row.GetValueOrDefault("SourceType"), CultureInfo.InvariantCulture)?.Trim().ToUpperInvariant();
        var sourceId = Convert.ToString(row.GetValueOrDefault("SourceId"), CultureInfo.InvariantCulture);
        if (!Guid.TryParse(sourceId, out var entryId) || entryId == Guid.Empty)
            throw new InvalidOperationException("The selected voucher does not contain a valid journal identity.");

        if (sourceType is "RCV" or "PAY")
        {
            var kind = sourceType == "RCV" ? CshKind.Receipt : CshKind.Payment;
            var voucher = AppHost.ResolveCompanyService<CshWin>(kind);
            voucher.Owner = this;
            if (!await voucher.OpenVoucherAsync(entryId))
                throw new InvalidOperationException("The selected cash voucher could not be opened.");
            voucher.Show();
            return;
        }

        if (sourceType == "JV")
        {
            var journal = AppHost.ResolveCompanyService<JrnWin>();
            journal.Owner = this;
            if (!await journal.OpenEntryAsync(entryId))
                throw new InvalidOperationException("The selected journal voucher could not be opened.");
            journal.Show();
            return;
        }

        throw new InvalidOperationException($"No voucher window is registered for source type '{sourceType}'.");
    }
}

