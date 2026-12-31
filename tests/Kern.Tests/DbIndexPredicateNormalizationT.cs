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

    [Theory]
    [InlineData("entry_kind IN ('PosEarn','PosRedeem')", "entry_kind = ANY (ARRAY['PosEarn'::text, 'PosRedeem'::text])")]
    [InlineData("is_deleted = 0", "is_deleted::text = ANY (ARRAY['0'::text, 'false'::text])")]
    [InlineData("lead_id IS NOT NULL AND is_deleted = 0", "(lead_id IS NOT NULL) AND (is_deleted = FALSE)")]
    [InlineData("withholding_amount > 0", "withholding_amount > (0)::numeric")]
    [InlineData("lower(trim(reference_no)) <> ''", "lower(trim(both from reference_no)) <> ''")]
    public void Equivalent_postgresql_predicate_forms_normalize_to_the_same_signature(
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

    [Theory]
    [InlineData("coalesce(cost_center_id, '00000000-0000-0000-0000-000000000000')", "coalesce(cost_center_id, '00000000-0000-0000-0000-000000000000'::uuid)")]
    [InlineData("lower(trim(reference_no))", "lower(trim(both from reference_no))")]
    [InlineData("period_end DESC", "period_end DESC")]
    public void Equivalent_index_terms_normalize_to_the_same_signature(string left, string right)
    {
        Assert.Equal(NormalizeTerm(left), NormalizeTerm(right));
    }

    [Fact]
    public void Descending_index_order_is_not_normalized_to_ascending()
    {
        Assert.NotEqual(NormalizeTerm("period_end DESC"), NormalizeTerm("period_end"));
    }

    [Fact]
    public void Function_call_parentheses_are_not_removed()
    {
        Assert.Equal(
            Normalize("lower(trim(reference_no)) <> ''"),
            Normalize("lower(trim(reference_no)) <> ''"));
        Assert.Contains("lower(trim(reference_no))", Normalize("lower(trim(reference_no)) <> ''"));
    }

    private static string NormalizeTerm(string value)
    {
        var method = typeof(DbConv).GetMethod(
            "NormalizeIndexTerm",
            BindingFlags.NonPublic | BindingFlags.Static);

        Assert.NotNull(method);
        return Assert.IsType<string>(method!.Invoke(null, new object[] { value }));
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
