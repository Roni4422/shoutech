using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Kern.Tests;

/// <summary>Combo/search/router guards (2026-12-18 sweep):
/// code-only combos show code + localized name; CRM stage/lost and
/// group-manager parent rows follow the UI language instead of one
/// fixed language; Enter on an empty LookupSuggest field opens the
/// search; Transfer Item Movement has no side "..." buttons and a
/// single exact-resolve key handler per field; BinWin filter fields
/// apply on Enter; the ribbon dispatch is exception-guarded with the
/// cataloged navigation error; Tools.Backup is a single key (File
/// backup window is Menu.Backup); dedupe-before-construct exists in
/// the central activator and is used by the definition-set and
/// sales-report router paths; save/post handlers flush grid edits.
/// Source guards only — no WPF — so the Linux job runs them too.</summary>
public sealed class CmbSrchRtrT
{
    [Theory]
    [InlineData("CcCard.cs", "ParentOption", "CostCenter.Code")]
    [InlineData("CstCard.cs", "GroupOption", "PartyGroup.Code")]
    [InlineData("RepCard.cs", "GroupOption", "SalesRepGroup.Code")]
    public void CodeOnlyCombosShowCodePlusLocalizedName(
        string file, string option, string codePath)
    {
        var code = Read("app", "Views", file);
        Assert.DoesNotContain(
            $"DisplayMemberPath = nameof({codePath})", code, StringComparison.Ordinal);
        Assert.Contains($"record {option}(", code, StringComparison.Ordinal);
        Assert.Contains("override string ToString() => Display;", code, StringComparison.Ordinal);
        Assert.Contains("NameAr", code, StringComparison.Ordinal);
        Assert.Contains("NameEn", code, StringComparison.Ordinal);
        Assert.Contains("\" - \" + name.Trim()", code, StringComparison.Ordinal);
    }

    [Fact]
    public void CrmStageAndLostReasonFollowUiLanguage()
    {
        var code = Read("app", "Views", "CrmOppWin.cs");
        Assert.DoesNotContain("nameof(CrmStage.NameEn)", code, StringComparison.Ordinal);
        Assert.DoesNotContain("nameof(CrmLostReason.NameEn)", code, StringComparison.Ordinal);
        Assert.Contains("LocalizedName(st.NameEn, st.NameAr)", code, StringComparison.Ordinal);
        Assert.Contains("LocalizedName(r.NameEn, r.NameAr)", code, StringComparison.Ordinal);
    }

    [Fact]
    public void GroupManagerParentRowIsNotAlwaysArabic()
    {
        var code = Read("app", "Views", "GrpMgW.cs");
        Assert.DoesNotContain("Code + \" - \" + NameAr", code, StringComparison.Ordinal);
        Assert.Contains("CurrentLanguageCode", code, StringComparison.Ordinal);
    }

    [Fact]
    public void LookupSuggestEmptyEnterOpensSearch()
    {
        var code = Read("app", "Views", "LookupSuggest.cs");
        // No non-empty-text precondition on either Enter branch.
        Assert.DoesNotContain(
            "Key.Enter && _openSearch is not null\n            && !string.IsNullOrWhiteSpace",
            code, StringComparison.Ordinal);
        Assert.Contains("OpenContextualSearch(string.Empty)", code, StringComparison.Ordinal);
        // Search-only fields browse on empty Enter, never auto-select.
        Assert.Contains("query.Length > 0 && matches.Count == 1", code, StringComparison.Ordinal);
    }

    [Fact]
    public void TransferItemMovementHasNoSideButtonsAndOneKeyHandlerPerField()
    {
        var code = Read("app", "Views", "WhsWin.xaml.cs");
        var start = code.IndexOf("class MatMergeWin", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var merge = code[start..];
        Assert.DoesNotContain("lookup.Content = \"...\"", merge, StringComparison.Ordinal);
        Assert.DoesNotContain("_sourceLookup", merge, StringComparison.Ordinal);
        Assert.DoesNotContain("_targetLookup", merge, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(merge, @"_sourceItem\.PreviewKeyDown \+="));
        Assert.Single(Regex.Matches(merge, @"_targetItem\.PreviewKeyDown \+="));
        // Exact match resolves in place before substring/search.
        Assert.Contains("string.Equals(item.Code, query", merge, StringComparison.Ordinal);
    }

    [Fact]
    public void BinWinFilterFieldsApplyOnEnter()
    {
        var code = Read("app", "Views", "BinWin.xaml.cs");
        Assert.Contains("FilterByBox.PreviewKeyDown += FilterField_PreviewKeyDown", code, StringComparison.Ordinal);
        Assert.Contains("FilterDatasetBox.PreviewKeyDown += FilterField_PreviewKeyDown", code, StringComparison.Ordinal);
        Assert.Contains("FilterFromPicker.PreviewKeyDown += FilterField_PreviewKeyDown", code, StringComparison.Ordinal);
        Assert.Contains("FilterToPicker.PreviewKeyDown += FilterField_PreviewKeyDown", code, StringComparison.Ordinal);
    }

    [Fact]
    public void RibbonDispatchIsGuardedAndBackupKeysAreSplit()
    {
        var mwin = Read("app", "Views", "MWin.xaml.cs");
        Assert.Contains("OnRibbonButtonClickCore(sender, e);", mwin, StringComparison.Ordinal);
        Assert.Contains("ErrorCodes.NavigationFailed", mwin, StringComparison.Ordinal);
        Assert.Contains("\"Menu.Backup\"", mwin, StringComparison.Ordinal);

        var xaml = Read("app", "Views", "MWin.xaml");
        var ribbonKeys = Regex.Matches(xaml,
                "<ribbon:RibbonButton[^>]*loc:LocProps\\.Key=\"([^\"]+)\"")
            .Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(1, ribbonKeys.Count(k => k == "Tools.Backup"));
        Assert.Equal(1, ribbonKeys.Count(k => k == "Menu.Backup"));

        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            var catalog = Read("app", "Resources", "Lang", lang + ".json");
            using var doc = System.Text.Json.JsonDocument.Parse(catalog);
            Assert.True(doc.RootElement.GetProperty("Menu")
                .TryGetProperty("Backup", out var backup)
                && !string.IsNullOrWhiteSpace(backup.GetString()),
                $"{lang}.json Menu.Backup missing");
        }
    }

    [Fact]
    public void DedupeBeforeConstructIsCentralAndUsedByRouters()
    {
        var winAct = Read("app", "SvcApp", "WinAct.cs");
        Assert.Contains("public static void Show<T>(Func<T> factory", winAct, StringComparison.Ordinal);
        Assert.Contains("TryActivateExisting<T>(modeKey)", winAct, StringComparison.Ordinal);

        var ribbonNav = Read("app", "SvcApp", "RibbonNav.cs");
        Assert.Contains("WindowActivator.Show(() => DefManagerWin.For(setKey), owner, setKey)",
            ribbonNav, StringComparison.Ordinal);

        var rptNav = Read("app", "SvcApp", "RptNav.cs");
        Assert.Contains("OpenSalesReport<T>", rptNav, StringComparison.Ordinal);
        Assert.Contains("WindowActivator.Show(create, owner)", rptNav, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("BankRecWin.cs", "_statementGrid.CommitEdit")]
    [InlineData("BarWin.cs", "_scheduleGrid.CommitEdit")]
    [InlineData("PosReturnWin.cs", "_exchangeGrid.CommitEdit")]
    [InlineData("PurRqW.cs", "_lines.CommitEdit")]
    public void SaveHandlersFlushGridEdits(string file, string anchor)
    {
        var code = Read("app", "Views", file);
        Assert.Contains(anchor, code, StringComparison.Ordinal);
        Assert.Contains("CommitEdit(DataGridEditingUnit.Cell", code, StringComparison.Ordinal);
        Assert.Contains("CommitEdit(DataGridEditingUnit.Row", code, StringComparison.Ordinal);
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
