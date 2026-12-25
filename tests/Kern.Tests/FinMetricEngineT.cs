using System;
using System.Collections.Generic;
using ShouTech.App.Reporting;
using Xunit;

namespace Kern.Tests;

public sealed class FinMetricEngineT
{
    private static readonly IReadOnlyDictionary<string, decimal> Values =
        new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase)
        {
            ["Revenue"] = 1000m,
            ["GrossProfit"] = 320m,
            ["OperatingProfit"] = 180m,
            ["NetIncome"] = 120m,
            ["AverageCapitalEmployed"] = 600m
        };

    [Fact]
    public void EvaluatesOperatorPrecedenceAndParentheses()
    {
        Assert.Equal(332m, FinMetricEngine.Evaluate("GrossProfit + 3 * 4", Values));
        Assert.Equal(323m / 3m, FinMetricEngine.Evaluate("(GrossProfit + 3) / 3", Values));
    }

    [Fact]
    public void EvaluatesFinancialRatiosFromNamedInputs()
    {
        Assert.Equal(0.32m, FinMetricEngine.Evaluate("GrossProfit / Revenue", Values));
        Assert.Equal(0.30m, FinMetricEngine.Evaluate(
            "OperatingProfit / AverageCapitalEmployed", Values));
    }

    [Fact]
    public void SupportsUnarySignsAndDecimalLiterals()
    {
        Assert.Equal(-7.5m, FinMetricEngine.Evaluate("-10 + 2.5", Values));
        Assert.Equal(8m, FinMetricEngine.Evaluate("-(2 - 10)", Values));
    }

    [Fact]
    public void RejectsUnknownInputsAndInvalidTokens()
    {
        Assert.Throws<KeyNotFoundException>(() =>
            FinMetricEngine.Evaluate("Revenue / MissingInput", Values));
        Assert.Throws<FormatException>(() =>
            FinMetricEngine.Evaluate("Revenue; DROP", Values));
        Assert.Throws<FormatException>(() =>
            FinMetricEngine.Evaluate("(Revenue + 1", Values));
    }

    [Fact]
    public void RejectsDivisionByZero()
    {
        Assert.Throws<DivideByZeroException>(() =>
            FinMetricEngine.Evaluate("Revenue / (GrossProfit - 320)", Values));
    }

    [Fact]
    public void ValidationChecksSyntaxAndAllowedInputsWithoutRequiringNonZeroData()
    {
        FinMetricEngine.Validate(
            "NetIncome / Revenue",
            new[] { "Revenue", "NetIncome" });
        Assert.Throws<KeyNotFoundException>(() =>
            FinMetricEngine.Validate("NetIncome / Margin", new[] { "Revenue", "NetIncome" }));
    }

    [Fact]
    public void ValidationIsSyntaxOnlyAndDoesNotEvaluateIntermediateArithmetic()
    {
        FinMetricEngine.Validate("Revenue / 0", new[] { "Revenue" });
        FinMetricEngine.Validate("79228162514264337593543950335 * 79228162514264337593543950335 + Revenue", new[] { "Revenue" });
        Assert.Throws<DivideByZeroException>(() => FinMetricEngine.Evaluate("Revenue / 0", Values));
    }


    [Fact]
    public void RejectsExcessiveParenthesisNestingWithoutAffectingValidExpressions()
    {
        var valid = new string('(', 64) + "1" + new string(')', 64);
        var invalid = new string('(', 65) + "1" + new string(')', 65);

        Assert.Equal(1m, FinMetricEngine.Evaluate(valid, Values));
        Assert.Throws<FormatException>(() => FinMetricEngine.Evaluate(invalid, Values));
    }

    [Fact]
    public void RejectsExcessiveUnaryNesting()
    {
        var valid = new string('+', 64) + "1";
        var invalid = new string('+', 65) + "1";

        Assert.Equal(1m, FinMetricEngine.Evaluate(valid, Values));
        Assert.Throws<FormatException>(() => FinMetricEngine.Evaluate(invalid, Values));
    }

    [Fact]
    public void TryEvaluateReportsNestingLimitAsAValidationFailure()
    {
        var expression = new string('(', 65) + "Revenue" + new string(')', 65);

        Assert.False(FinMetricEngine.TryEvaluate(expression, Values, out var value, out var error));
        Assert.Equal(0m, value);
        Assert.Contains("nesting", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RejectsExpressionsAboveTheConfiguredLengthLimit()
    {
        var expression = new string('1', 513);
        Assert.Throws<FormatException>(() => FinMetricEngine.Evaluate(expression, Values));
        Assert.Throws<FormatException>(() => FinMetricEngine.Validate(expression, new[] { "Revenue" }));
    }

    [Fact]
    public void TryEvaluateReturnsFailureInsteadOfThrowing()
    {
        var success = FinMetricEngine.TryEvaluate("Revenue / 0", Values, out var value, out var error);
        Assert.False(success);
        Assert.Equal(0m, value);
        Assert.NotEmpty(error);
    }
}
