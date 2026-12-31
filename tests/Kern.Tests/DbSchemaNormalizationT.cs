using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

public sealed class DbSchemaNormalizationT
{
    [Theory]
    [InlineData("0", "integer", "false", "boolean", true)]
    [InlineData("1", "integer", "true", "boolean", true)]
    [InlineData("0", "integer", "true", "boolean", false)]
    [InlineData("1", "integer", "false", "boolean", false)]
    [InlineData("1", "integer", "1", "integer", true)]
    public void Defaults_are_compared_after_supported_integer_boolean_conversion(
        string left, string leftType, string right, string rightType, bool expectedEqual)
    {
        var normalize = typeof(DbConv).GetMethod(
            "NormalizeDefaultExpressionForComparison",
            BindingFlags.NonPublic | BindingFlags.Static);

        Assert.NotNull(normalize);
        var leftNormalized = Assert.IsType<string>(
            normalize!.Invoke(null, new object[] { left, leftType, rightType }));
        var rightNormalized = Assert.IsType<string>(
            normalize.Invoke(null, new object[] { right, rightType, leftType }));

        Assert.Equal(expectedEqual, string.Equals(
            leftNormalized, rightNormalized, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("is_deleted IN (0, 1)", "integer", "boolean", true)]
    [InlineData("is_deleted IN (0, 2)", "integer", "boolean", false)]
    [InlineData("is_deleted IN (0, 1)", "integer", "integer", false)]
    [InlineData("is_deleted IN (0, 1)", "text", "boolean", false)]
    [InlineData("amount IN (0, 1)", "integer", "boolean", true)]
    public void SQLite_boolean_domain_checks_are_omitted_only_for_native_boolean_columns(
        string expression, string sourceType, string targetType, bool expected)
    {
        var method = typeof(DbConv).GetMethod(
            "IsBooleanDomainCheck",
            BindingFlags.NonPublic | BindingFlags.Static);

        Assert.NotNull(method);
        var actual = Assert.IsType<bool>(
            method!.Invoke(null, new object[] { expression, sourceType, targetType }));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Combined_postgresql_trigger_events_match_separate_sqlite_triggers()
    {
        var combined = TriggerShapes("purchase_match_evaluations", "before", "row", "update,delete");
        var update = TriggerShapes("purchase_match_evaluations", "BEFORE", "ROW", "update");
        var delete = TriggerShapes("purchase_match_evaluations", "before", "row", "delete");

        Assert.Equal(update.Concat(delete).OrderBy(x => x, StringComparer.Ordinal), combined);
    }

    [Fact]
    public void Trigger_event_normalization_does_not_drop_or_merge_distinct_events()
    {
        var shapes = TriggerShapes("orders", "before", "row", "insert,update,delete,truncate");

        Assert.Equal(4, shapes.Count);
        Assert.Contains("orders|before|row|insert", shapes);
        Assert.Contains("orders|before|row|update", shapes);
        Assert.Contains("orders|before|row|delete", shapes);
        Assert.Contains("orders|before|row|truncate", shapes);
    }

    private static IReadOnlyList<string> TriggerShapes(
        string table, string timing, string rowLevel, string events)
    {
        var method = typeof(DbConv).GetMethod(
            "BuildTriggerShapeSignatures",
            BindingFlags.NonPublic | BindingFlags.Static);

        Assert.NotNull(method);
        return Assert.IsAssignableFrom<IEnumerable<string>>(
            method!.Invoke(null, new object[] { table, timing, rowLevel, events }))
            .ToArray();
    }
}
