using System;
using System.IO;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Voucher monitor (Man 2026-12-25): dangerous, admin only, and
/// automatic — it shows voucher errors (numbering, FX deviation,
/// balance, accounts, periods) instead of hand-editing vouchers.
/// Source guards, no WPF.
/// </summary>
public sealed class VchMonT
{
    [Fact]
    public void RibbonRouteIsAdminOnlyAndOpensMonitor()
    {
        var nav = Read("app", "SvcApp", "RibbonNav.cs");
        Assert.Contains("Bonds.MonitorVouchers", nav, StringComparison.Ordinal);
        Assert.Contains("UsrSession.IsAdministrator", nav, StringComparison.Ordinal);
        Assert.Contains("Show(new VchMonWin(), owner)", nav, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "case \"Bonds.MonitorVouchers\": RptNav.OpenJournalList(owner);",
            nav, StringComparison.Ordinal);
        var mwin = Read("app", "Views", "MWin.xaml.cs");
        Assert.Contains("BondsMonitoringGroup.Visibility", mwin, StringComparison.Ordinal);
        var win = Read("app", "Views", "VchMon.cs");
        Assert.Contains("if (!UsrSession.IsAdministrator)", win, StringComparison.Ordinal);
    }

    [Fact]
    public void AutomaticChecksCoverNumberingFxAndBalance()
    {
        var rpt = Read("app", "SvcApp", "Rpt.cs");
        foreach (var check in new[]
                 {
                     "Unbalanced", "MissingNumber", "DuplicateNumber",
                     "NumberGap", "NumberOutOfOrder", "FxDeviation",
                     "FxNoBulletin", "BaseMismatch", "BadAccount",
                     "ClosedPeriod", "OldDraft", "DuplicateSuspect"
                 })
            Assert.Contains($"\"{check}\"", rpt, StringComparison.Ordinal);
        Assert.Contains("currency_rates", rpt, StringComparison.Ordinal);
    }

    [Fact]
    public void LabelsExistInFourLanguages()
    {
        foreach (var lang in new[] { "Ar", "En", "Fr", "Tr" })
        {
            var json = Read("app", "Resources", "Lang", lang + ".json");
            Assert.Contains("\"VchMon\"", json, StringComparison.Ordinal);
            Assert.Contains("\"ChkFxDeviation\"", json, StringComparison.Ordinal);
            Assert.Contains("\"ChkNumberGap\"", json, StringComparison.Ordinal);
            Assert.Contains("\"AdminOnly\"", json, StringComparison.Ordinal);
        }
        var ar = Read("app", "Resources", "Lang", "Ar.json");
        Assert.Contains("مراقبة السندات للأدمن فقط", ar, StringComparison.Ordinal);
        Assert.Contains("انحراف سعر الصرف عن النشرة", ar, StringComparison.Ordinal);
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
