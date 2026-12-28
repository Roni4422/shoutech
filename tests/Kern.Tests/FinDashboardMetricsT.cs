using System;
using ShouTech.App.Reporting;
using Xunit;

namespace Kern.Tests;

public sealed class FinDashboardMetricsT
{
    [Fact]
    public void DsoUsesAverageReceivablesAndCreditSalesForSamePeriod()
    {
        var dso = FinDashboardMetrics.CalculateDso(
            openingReceivables: 80_000m,
            closingReceivables: 120_000m,
            netCreditSales: 600_000m,
            periodDays: 90);

        Assert.Equal(15m, dso);
    }

    [Fact]
    public void DsoReturnsNullWhenCreditSalesAreNotPositive()
    {
        Assert.Null(FinDashboardMetrics.CalculateDso(100m, 120m, 0m, 30));
        Assert.Null(FinDashboardMetrics.CalculateDso(100m, 120m, -1m, 30));
    }

    [Fact]
    public void DsoReturnsNullForNegativeAverageReceivables()
    {
        Assert.Null(FinDashboardMetrics.CalculateDso(-100m, -50m, 500m, 30));
    }

    [Fact]
    public void DsoAllowsZeroReceivablesAndRejectsInvalidPeriod()
    {
        Assert.Equal(0m, FinDashboardMetrics.CalculateDso(0m, 0m, 500m, 30));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FinDashboardMetrics.CalculateDso(10m, 20m, 100m, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FinDashboardMetrics.CalculateDso(10m, 20m, 100m, -1));
    }

    [Fact]
    public void AgingAggregationTotalsBucketsOverdueAndInvoiceCount()
    {
        var totals = FinDashboardMetrics.AggregateAging(new[]
        {
            new ReceivablesAgingRow(100m, 50m, 25m, 10m, 4),
            new ReceivablesAgingRow(200m, 30m, 15m, 5m, 3)
        });

        Assert.Equal(300m, totals.Days0To30);
        Assert.Equal(80m, totals.Days31To60);
        Assert.Equal(40m, totals.Days61To90);
        Assert.Equal(15m, totals.Days90Plus);
        Assert.Equal(435m, totals.Total);
        Assert.Equal(135m, totals.Overdue);
        Assert.Equal(7, totals.InvoiceCount);
        Assert.Equal(135m / 435m * 100m, totals.OverduePercent);
    }

    [Fact]
    public void AgingPreservesSignedCreditAdjustmentsAndHandlesEmptyInput()
    {
        var totals = FinDashboardMetrics.AggregateAging(new[]
        {
            new ReceivablesAgingRow(100m, 0m, 0m, 0m, 1),
            new ReceivablesAgingRow(-20m, 0m, 0m, 0m, 1)
        });

        Assert.Equal(80m, totals.Total);
        Assert.Equal(0m, totals.Overdue);
        Assert.Equal(0m, totals.OverduePercent);

        var empty = FinDashboardMetrics.AggregateAging(
            Array.Empty<ReceivablesAgingRow>());
        Assert.Equal(0m, empty.Total);
        Assert.Null(empty.OverduePercent);
        Assert.Equal(0, empty.InvoiceCount);
    }

    [Fact]
    public void AgingRejectsNullInput()
    {
        Assert.Throws<ArgumentNullException>(() =>
            FinDashboardMetrics.AggregateAging(null!));
    }
}
