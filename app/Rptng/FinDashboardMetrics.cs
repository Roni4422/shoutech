#nullable enable

using System;
using System.Collections.Generic;

namespace ShouTech.App.Reporting;

/// <summary>
/// Deterministic financial dashboard calculations over already-authorized,
/// company-scoped report data. This type performs no database access.
/// </summary>
public static class FinDashboardMetrics
{
    /// <summary>
    /// Calculates days sales outstanding using average opening/closing
    /// receivables divided by net credit sales for the same period.
    /// Returns null when credit sales are not positive or the average
    /// receivables balance is negative; zero is a valid result.
    /// </summary>
    public static decimal? CalculateDso(
        decimal openingReceivables,
        decimal closingReceivables,
        decimal netCreditSales,
        int periodDays)
    {
        if (periodDays <= 0)
            throw new ArgumentOutOfRangeException(
                nameof(periodDays), "The reporting period must contain at least one day.");

        if (netCreditSales <= 0m)
            return null;

        var averageReceivables =
            checked((openingReceivables + closingReceivables) / 2m);

        if (averageReceivables < 0m)
            return null;

        var daysSalesOutstanding = checked(
            averageReceivables / netCreditSales * periodDays);
        return decimal.Round(daysSalesOutstanding, 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// Aggregates the existing invoice-age buckets without changing their
    /// signed accounting values. The caller must supply rows from the
    /// active company's authorized invoice-age query.
    /// </summary>
    public static ReceivablesAgingTotals AggregateAging(
        IEnumerable<ReceivablesAgingRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);

        decimal current = 0m;
        decimal days31To60 = 0m;
        decimal days61To90 = 0m;
        decimal over90 = 0m;
        var invoiceCount = 0;

        foreach (var row in rows)
        {
            current = checked(current + row.Days0To30);
            days31To60 = checked(days31To60 + row.Days31To60);
            days61To90 = checked(days61To90 + row.Days61To90);
            over90 = checked(over90 + row.Days90Plus);
            invoiceCount = checked(invoiceCount + row.InvoiceCount);
        }

        return new ReceivablesAgingTotals(
            current, days31To60, days61To90, over90, invoiceCount);
    }
}

public readonly record struct ReceivablesAgingRow(
    decimal Days0To30,
    decimal Days31To60,
    decimal Days61To90,
    decimal Days90Plus,
    int InvoiceCount);

public readonly record struct ReceivablesAgingTotals(
    decimal Days0To30,
    decimal Days31To60,
    decimal Days61To90,
    decimal Days90Plus,
    int InvoiceCount)
{
    public decimal Total => checked(
        Days0To30 + Days31To60 + Days61To90 + Days90Plus);

    public decimal Overdue => checked(
        Days31To60 + Days61To90 + Days90Plus);

    public decimal? OverduePercent
        => Total == 0m ? null : checked(Overdue / Total * 100m);
}
