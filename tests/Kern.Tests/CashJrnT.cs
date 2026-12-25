using System;
using System.IO;
using Xunit;

namespace Kern.Tests;

/// <summary>Cash journal guards (Man 2026-12-25): no start window,
/// today-today default, report and entry in one window, five
/// buttons plus Preview/Print, one-row entry whose one side is
/// the cash account, no deferred entry, origin-only edit/delete.</summary>
public sealed class CashJrnT
{
    private static string Read(params string[] parts)
        => File.ReadAllText(Path.Combine(FindRepoRoot(), Path.Combine(parts)))
            .Replace("\r\n", "\n");

    [Fact]
    public void CashJournalIsEntryAndReportWithoutStartWindow()
    {
        var win = Read("app", "Views", "CashJrn.cs");
        Assert.Contains("public sealed class CashJournalWin : BaseWin", win);
        Assert.DoesNotContain("CashJournalWin : RptBase", win);
        // From/to default to today-today, loaded directly on open.
        Assert.Contains("_from = new() { SelectedDate = DateTime.Today }", win);
        Assert.Contains("_to = new() { SelectedDate = DateTime.Today }", win);
        Assert.Contains("Loaded += async (_, _) => await ReloadAsync();", win);
        // Five buttons plus Preview/Print; no More.
        foreach (var key in new[]
                 {
                     "Common.New", "Common.Edit", "Common.Delete",
                     "Common.Cancel", "Common.Preview", "Common.Print",
                     "Common.Close"
                 })
            Assert.Contains($"\"{key}\"", win);
        Assert.DoesNotContain("Common.More", win);
        // Man's columns, search cells (no combos), mandatory cores.
        foreach (var col in new[]
                 {
                     "_colAccount", "_colDebit", "_colCredit",
                     "_colCurrency", "_colEquivalent", "_colStatement"
                 })
            Assert.Contains(col, win);
        Assert.Contains("GridSrchCell.Attach(_grid, _colAccount", win);
        Assert.Contains("GridSrchCell.Attach(_grid, _colCurrency", win);
        Assert.DoesNotContain("DataGridComboBoxColumn", win);
        Assert.Contains("SetColumnMandatory(core, true)", win);
        // One row = one voucher, one side is the cash account,
        // posted immediately in the CSH series (never deferred).
        Assert.Contains("new JournalLineRequest(cashId, 0m, amount, statement)", win);
        Assert.Contains("new JournalLineRequest(cashId, amount, 0m, statement)", win);
        Assert.Contains("NextDocumentNumber(\n                CurrentCompanyCode, \"CSH\"", win);
        Assert.Contains("await journal.PostAsync(id, CurrentUserId);", win);
        // Origin-only edit/delete; posted correction by reversal.
        Assert.Contains("DocNo.StartsWith(\"CSH-\"", win);
        Assert.Contains("CashJournal.OriginOnly", win);
        Assert.Contains("journal.ReverseAsync(row.EntryId", win);

        var clo = Read("app", "Views", "CloAcW.cs");
        Assert.DoesNotContain("class CashJournalWin", clo);

        var rpt = Read("app", "SvcApp", "Rpt.cs");
        Assert.Contains("CashJournalLinesAsync", rpt);
        Assert.Contains("ca.account_code = $cash", rpt);
        Assert.Contains("a.account_code <> $cash", rpt);
    }

    [Fact]
    public void CashJournalTranslationsExistInFourLanguages()
    {
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            var json = Read("app", "Resources", "Lang", lang + ".json");
            Assert.Contains("\"CashJournal\": {", json);
            foreach (var key in new[]
                     {
                         "Equivalent", "Statement", "CashAccount",
                         "CashIn", "CashOut", "OriginOnly", "Saved"
                     })
                Assert.Contains($"\"{key}\"", json);
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj"))
                || Directory.Exists(Path.Combine(dir.FullName, "app", "Views")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Repository root not found.");
    }
}
