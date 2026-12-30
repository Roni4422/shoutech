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
    public void Normalize_FoldsArabicIndicDigitsToWestern()
    {
        // Stored codes/barcodes are Western digits; a search typed
        // with Arabic-Indic digits must still match them.
        Assert.Equal("123", LookupSearch.Normalize("\u0661\u0662\u0663"));
        Assert.Equal("456", LookupSearch.Normalize("\u06F4\u06F5\u06F6"));
        Assert.True(LookupSearch.MatchScore("Item 123", "\u0661\u0662\u0663") > 0);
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
    public void MatchScore_BarcodePartialAndMultiTokenContains()
    {
        // Field/table search priority: barcode/code fragments and
        // multi-token partial names must match centrally.
        Assert.True(LookupSearch.MatchScore("Rice 5kg", "690123", "690123456789") > 0);
        Assert.True(LookupSearch.MatchScore("Al Noor Trading Company", "noor trad") > 0);
        Assert.True(LookupSearch.MatchScore("Al Noor Trading Company", "trad noor") > 0);
        Assert.Equal(0, LookupSearch.MatchScore("Al Noor Trading Company", "noor xyz"));
    }

    [Fact]
    public void MatchScore_ArabicTransliterationCompletesLatinAccount()
    {
        // Man 2026-12-30 (Al-Ameen 7 video): typing «كي نت» in the
        // first field completed the KNET account at once. Every
        // search field/cell behaves the same centrally.
        Assert.True(LookupSearch.MatchScore("132 KNET K-Net", "كي نت") > 0);
        Assert.True(LookupSearch.MatchScore("حساب كي نت", "knet") > 0);
        Assert.True(LookupSearch.MatchScore("Visa account", "فيزا") > 0);
        Assert.True(LookupSearch.MatchScore("Cash box", "كاش") > 0);
        // Multi-part any order with Arabic-Indic digits still holds.
        Assert.True(LookupSearch.MatchScore(
            "رخام عماني فاتح طول 160*30 2سم", "عما ١٦٠ ٣٠") > 0);
        Assert.Equal(0, LookupSearch.MatchScore("132 KNET", "كي فيزا"));
    }

    [Fact]
    public void Resolve_ExactAndUniquePartialPlaceInPlace()
    {
        var rows = new[]
        {
            new Row("C-10", "Al Noor"),
            new Row("C-20", "Al Safa"),
            new Row("C-30", "Main Trading")
        };

        var exact = LookupSearch.Resolve(rows, "c-20", x => x.Name, x => x.Code);
        Assert.Equal(LookupSearch.ResolutionKind.Exact, exact.Kind);
        Assert.Equal("C-20", exact.Match?.Code);

        var unique = LookupSearch.Resolve(rows, "safa", x => x.Name, x => x.Code);
        Assert.Equal(LookupSearch.ResolutionKind.UniquePartial, unique.Kind);
        Assert.Equal("C-20", unique.Match?.Code);
    }

    [Fact]
    public void Resolve_NoneAndMultipleOpenSearchWindow()
    {
        var rows = new[]
        {
            new Row("C-10", "Al Noor"),
            new Row("C-20", "Al Safa"),
            new Row("C-30", "Noor Trading")
        };

        var multiple = LookupSearch.Resolve(rows, "noor", x => x.Name, x => x.Code);
        Assert.Equal(LookupSearch.ResolutionKind.Ambiguous, multiple.Kind);
        Assert.Null(multiple.Match);
        Assert.Equal(2, multiple.Candidates.Count);

        var none = LookupSearch.Resolve(rows, "xyz", x => x.Name, x => x.Code);
        Assert.Equal(LookupSearch.ResolutionKind.None, none.Kind);
        Assert.Null(none.Match);
        Assert.Empty(none.Candidates);
    }

    [Fact]
    public void MatchScore_MultiPartNameAndDimensions()
    {
        // Owner example: parts of the name plus dimensions, in any
        // order, Arabic-Indic digits, bring the item.
        const string item = "\u0631\u062E\u0627\u0645 \u0639\u0645\u0627\u0646\u064A \u0641\u0627\u062A\u062D \u0637\u0648\u0644 160*30 2\u0633\u0645";
        Assert.True(LookupSearch.MatchScore(item, "\u0639\u0645\u0627 \u0661\u0666\u0660 \u0663\u0660") > 0);
        Assert.True(LookupSearch.MatchScore(item, "30 160 \u0639\u0645\u0627") > 0);
        Assert.True(LookupSearch.MatchScore(item, "160x30") > 0);
        Assert.True(LookupSearch.MatchScore(item, "160*30 2 \u0633\u0645") > 0);
        Assert.Equal(0, LookupSearch.MatchScore(item, "\u0639\u0645\u0627 160 40"));
        // Exact dimension parts rank above mere digit fragments.
        Assert.True(LookupSearch.MatchScore(item, "160 30") >
                    LookupSearch.MatchScore("Item 1600 300", "160 30"));
    }

    private sealed record Row(string Code, string Name);
}
