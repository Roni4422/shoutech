using System.Collections.Generic;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

public sealed class LookupSearchTests
{
    [Theory]
    [InlineData("AL NOOR", "al noor")]
    [InlineData("\u0623\u062D\u0645\u062F", "\u0627\u062D\u0645\u062F")]
    [InlineData("\u0625\u0628\u0631\u0627\u0647\u064A\u0645", "\u0627\u0628\u0631\u0627\u0647\u064A\u0645")]
    [InlineData("\u0645\u064F\u062D\u064E\u0645\u064E\u0651\u062F", "\u0645\u062D\u0645\u062F")]
    [InlineData("\u0639\u0644\u0649", "\u0639\u0644\u064A")]
    public void Normalize_HandlesCaseAndCommonArabicVariants(string input, string expected)
    {
        Assert.Equal(expected, LookupSearch.Normalize(input));
    }

    [Fact]
    public void MatchScore_PrioritizesExactCodeThenPrefixesThenContains()
    {
        Assert.True(LookupSearch.MatchScore("Customer Al Noor", "C-10", "C-10") >
                    LookupSearch.MatchScore("Customer C-10 archive", "C-10"));
        Assert.True(LookupSearch.MatchScore("Al Noor Trading", "al") >
                    LookupSearch.MatchScore("Main branch Al Noor", "al"));
        Assert.True(LookupSearch.MatchScore("Main branch Al Noor", "noor") > 0);
        Assert.Equal(0, LookupSearch.MatchScore("Main branch Al Noor", "xyz"));
    }

    [Fact]
    public void Rank_ReturnsRelevantRowsFirstAndKeepsStableOrderForTies()
    {
        var rows = new[]
        {
            new Row("C-20", "Al Noor Trading"),
            new Row("C-10", "Al Noor"),
            new Row("X-10", "Main branch Al Noor")
        };

        var result = LookupSearch.Rank(rows, "Al Noor", x => x.Name, x => x.Code);

        Assert.Collection(result,
            x => Assert.Equal("C-10", x.Code),
            x => Assert.Equal("C-20", x.Code),
            x => Assert.Equal("X-10", x.Code));
    }

    [Fact]
    public void Rank_EmptyQueryPreservesSourceOrderAndHonorsLimit()
    {
        var rows = new List<Row>
        {
            new("A", "Alpha"),
            new("B", "Beta"),
            new("C", "Gamma")
        };

        var result = LookupSearch.Rank(rows, " ", x => x.Name, take: 2);

        Assert.Equal(new[] { "A", "B" }, System.Linq.Enumerable.Select(result, x => x.Code));
    }

    [Fact]
    public void Rank_SearchesCombinedFieldsWithArabicNormalization()
    {
        var rows = new[]
        {
            new SearchRow("", "M-10", "\u0623\u062D\u0645\u062F Trading"),
            new SearchRow("legacy searchable text", "M-20", "Other material")
        };

        var result = LookupSearch.Rank(
            rows,
            "\u0627\u062D\u0645\u062F",
            x => string.Join(" ", new[] { x.SearchText, x.Code, x.Name }));

        Assert.Single(result);
        Assert.Equal("M-10", result[0].Code);
    }

    private sealed record SearchRow(string SearchText, string Code, string Name);
    private sealed record Row(string Code, string Name);
}
