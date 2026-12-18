using System;
using System.Collections.Generic;
using ShouTech.App.Reporting;
using Xunit;

namespace Kern.Tests;

/// <summary>Analysis phase 2026-12-09: pivot engine over the filtered
/// report/designer dataset (dimensions, measures, slicer, buckets,
/// sort, drillthrough source rows, saved-view spec round-trip).</summary>
public sealed class PivotT
{
    private static IReadOnlyDictionary<string, object?> Row(
        string city, string month, decimal amount, string channel = "Retail")
        => new Dictionary<string, object?>
        {
            ["City"] = city, ["Channel"] = channel,
            ["Date"] = DateTime.Parse(month), ["Amount"] = amount
        };

    private static readonly IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows =
        new[]
        {
            Row("Amman", "2026-01-05", 100m),
            Row("Amman", "2026-01-20", 50m, "Wholesale"),
            Row("Amman", "2026-02-02", 30m),
            Row("Irbid", "2026-01-11", 70m),
            Row("Irbid", "2026-02-15", -20m)
        };

    [Fact]
    public void Sum_ByRowAndColumn_WithTotalsAndDrill()
    {
        var result = Pivot.Build(Rows, new PivotSpec
        {
            RowField = "City", ColField = "Channel", MeasureField = "Amount"
        });
        Assert.Equal(130m, result.Cell("Amman", "Retail"));
        Assert.Equal(50m, result.Cell("Amman", "Wholesale"));
        Assert.Equal(180m, result.RowTotals["Amman"]);
        Assert.Equal(50m, result.ColTotals["Wholesale"]);
        Assert.Equal(230m, result.GrandTotal);
        Assert.Equal(2, result.SourceRows[("Amman", "Retail")].Count);
    }

    [Fact]
    public void Aggregates_CountAverageMinMax()
    {
        foreach (var (agg, expected) in new[]
                 {
                     (PivotAgg.Count, 3m), (PivotAgg.Average, 60m),
                     (PivotAgg.Min, 30m), (PivotAgg.Max, 100m)
                 })
        {
            var result = Pivot.Build(Rows, new PivotSpec
            {
                RowField = "City", MeasureField = "Amount", Aggregate = agg
            });
            Assert.Equal(expected, result.RowTotals["Amman"]);
        }
    }

    [Fact]
    public void Slicer_FiltersBeforeGrouping()
    {
        var result = Pivot.Build(Rows, new PivotSpec
        {
            RowField = "City", MeasureField = "Amount",
            SlicerField = "Channel", SlicerValues = new() { "Retail" }
        });
        Assert.Equal(4, result.FilteredRowCount);
        Assert.Equal(180m, result.GrandTotal);
    }

    [Fact]
    public void DateBuckets_MonthQuarterYearWeek()
    {
        var month = Pivot.Build(Rows, new PivotSpec
        {
            RowField = "Date", MeasureField = "Amount",
            Bucket = PivotBucket.Month
        });
        Assert.Equal(new[] { "2026-01", "2026-02" }, month.RowLabels);
        Assert.Equal(220m, month.RowTotals["2026-01"]);
        Assert.Equal("2026-Q1", Pivot.BucketLabel(
            new DateTime(2026, 2, 1), PivotBucket.Quarter));
        Assert.Equal("2026", Pivot.BucketLabel(
            new DateTime(2026, 2, 1), PivotBucket.Year));
        Assert.StartsWith("2026-W", Pivot.BucketLabel(
            new DateTime(2026, 2, 1), PivotBucket.Week));
    }

    [Fact]
    public void Sort_ByValueDescending()
    {
        var result = Pivot.Build(Rows, new PivotSpec
        {
            RowField = "City", MeasureField = "Amount",
            Sort = PivotSort.ValueDescending
        });
        Assert.Equal(new[] { "Amman", "Irbid" }, result.RowLabels);
    }

    [Fact]
    public void Spec_RoundTripsThroughJson()
    {
        var spec = new PivotSpec
        {
            RowField = "City", ColField = "Channel", MeasureField = "Amount",
            Aggregate = PivotAgg.Average, Bucket = PivotBucket.Month,
            Chart = PivotChart.Line, Conditional = PivotCond.ColorScale,
            SlicerField = "Channel", SlicerValues = new() { "Retail" }
        };
        var loaded = PivotSpec.FromJson(spec.ToJson());
        Assert.Equal("City", loaded.RowField);
        Assert.Equal(PivotAgg.Average, loaded.Aggregate);
        Assert.Equal(PivotChart.Line, loaded.Chart);
        Assert.Equal(new[] { "Retail" }, loaded.SlicerValues);
    }

    [Fact]
    public void MissingDimension_BecomesBlankLabel()
    {
        var rows = new IReadOnlyDictionary<string, object?>[]
        {
            new Dictionary<string, object?> { ["Amount"] = 5m }
        };
        var result = Pivot.Build(rows, new PivotSpec
        {
            RowField = "City", MeasureField = "Amount"
        });
        Assert.Equal(new[] { Pivot.Blank }, result.RowLabels);
        Assert.Equal(5m, result.GrandTotal);
    }
}
