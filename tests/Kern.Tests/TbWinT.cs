using System;
using System.IO;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Trial balance guard (Man 2026-12-25): the report needs NO
/// start/options window, lists every account, and its visible
/// columns after the account are exactly Debit, Credit, Debit
/// balance, Credit balance — with rich integrated top filters
/// and translations in all four languages.
/// </summary>
public class TrialBalanceWindowGuardTests
{
    [Fact]
    public void TrialBalance_OpensDirectly_WithMansFourColumns()
    {
        var source = Read("app", "Views", "CloAcW.cs");
        var start = source.IndexOf("public sealed class TrialBalanceWin", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = source.IndexOf("public sealed class CurrencyBalWin", start, StringComparison.Ordinal);
        Assert.True(end > start);
        var window = source[start..end];

        Assert.Contains("ShowOptionsOnOpen => false", window);
        var debit = window.IndexOf("\"Debit\", HeaderTextKey = \"Reports.Col.Debit\"", StringComparison.Ordinal);
        var credit = window.IndexOf("\"Credit\", HeaderTextKey = \"Reports.Col.Credit\"", StringComparison.Ordinal);
        var debitBalance = window.IndexOf("\"DebitBalance\", HeaderTextKey = \"Reports.Col.DebitBalance\"", StringComparison.Ordinal);
        var creditBalance = window.IndexOf("\"CreditBalance\", HeaderTextKey = \"Reports.Col.CreditBalance\"", StringComparison.Ordinal);
        Assert.True(debit >= 0 && debit < credit && credit < debitBalance && debitBalance < creditBalance,
            "visible columns must be Debit, Credit, Debit balance, Credit balance in order");
        // Rich integrated filters, not a bare date pair.
        foreach (var key in new[]
                 {
                     "\"Account\"", "\"IncludeChildren\"", "\"AccountType\"", "\"Level\"",
                     "\"Customer\"", "\"Supplier\"", "\"CostCenter\"", "\"Currency\"",
                     "\"From\"", "\"To\"", "\"Status\"", "\"Search\"",
                     "\"ShowMain\"", "\"ShowSub\"", "\"ShowEmpty\"", "\"ShowBalanced\"",
                     "\"Side\"", "\"MinBalance\"", "\"SortBy\""
                 })
            Assert.Contains($"Key = {key}", window);
    }

    [Fact]
    public void TrialBalance_KeysExistInAllFourLanguages()
    {
        foreach (var lang in new[] { "Ar", "En", "Fr", "Tr" })
        {
            var json = Read("app", "Resources", "Lang", lang + ".json");
            foreach (var key in new[]
                     {
                         "\"DebitBalance\"", "\"CreditBalance\"",
                         "\"OpeningDebit\"", "\"OpeningCredit\"", "\"LineCount\"",
                         "\"ActiveOnly\"", "\"ShowMain\"", "\"ShowSub\"",
                         "\"ShowEmpty\"", "\"ShowBalanced\"", "\"MinBalance\"",
                         "\"SortBy\"", "\"SortCode\"", "\"Balanced\"", "\"Unbalanced\""
                     })
                Assert.Contains(key, json);
        }
    }

    private static string Read(params string[] parts)
        => File.ReadAllText(Path.Combine(FindRepoRoot(), Path.Combine(parts)));

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null
            && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName
            ?? throw new InvalidOperationException("repo root not found");
    }
}
