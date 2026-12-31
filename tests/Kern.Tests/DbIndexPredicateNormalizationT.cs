using System;
using System.Reflection;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

public sealed class DbIndexPredicateNormalizationT
{
    [Theory]
    [InlineData("is_deleted = 0", "(is_deleted = FALSE)")]
    [InlineData("((bom_id IS NOT NULL) AND (is_deleted = FALSE))", "bom_id IS NOT NULL AND is_deleted = 0")]
    [InlineData("((doc_kind = 'POS') AND (is_deleted = FALSE))", "doc_kind = 'POS' AND is_deleted = 0")]
    [InlineData("source_kind = 'ADVANCE'::text", "source_kind = 'ADVANCE'")]
    [InlineData("coalesce(cost_center_id, '00000000-0000-0000-0000-000000000000'::uuid) IS NOT NULL", "coalesce(cost_center_id, '00000000-0000-0000-0000-000000000000') IS NOT NULL")]
    public void Equivalent_provider_predicates_normalize_to_the_same_signature(
        string sqlitePredicate, string postgresPredicate)
    {
        Assert.Equal(Normalize(sqlitePredicate), Normalize(postgresPredicate));
    }

    [Fact]
    public void Different_boolean_values_remain_distinct()
    {
        Assert.NotEqual(Normalize("is_deleted = 0"), Normalize("is_deleted = 1"));
    }

    [Fact]
    public void Parentheses_that_change_or_precedence_are_preserved()
    {
        var grouped = Normalize("(a = 1 OR b = 2) AND c = 3");
        var ungrouped = Normalize("a = 1 OR b = 2 AND c = 3");

        Assert.NotEqual(grouped, ungrouped);
    }

    [Fact]
    public void Function_call_parentheses_are_not_removed()
    {
        Assert.Equal(
            Normalize("lower(trim(reference_no)) <> ''"),
            Normalize("lower(trim(reference_no)) <> ''"));
        Assert.Contains("lower(trim(reference_no))", Normalize("lower(trim(reference_no)) <> ''"));
    }

    private static string Normalize(string value)
    {
        var method = typeof(DbConv).GetMethod(
            "NormalizeIndexPredicate",
            BindingFlags.NonPublic | BindingFlags.Static);

        Assert.NotNull(method);
        return Assert.IsType<string>(method!.Invoke(null, new object[] { value }));
    }
}
