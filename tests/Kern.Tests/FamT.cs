using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using ShouTech.App.Views;
using Xunit;

namespace Kern.Tests;

/// <summary>Window-family uniformity guards (docs/FAMILY_CONSISTENCY.md):
/// report windows inherit the family Silver tint from RptBase with no
/// per-report override, and the voucher entry windows declare their
/// essential purpose verbs so overflow never buries them.</summary>
public sealed class FamT
{
    [Fact]
    public void ReportWindowsDoNotOverrideFamilyTint()
    {
        var root = FindRepoRoot();
        var offenders = new List<string>();
        foreach (var file in Directory.GetFiles(
                     Path.Combine(root, "app", "Views"), "*.cs", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(file) == "RptBase.cs") continue;
            var text = File.ReadAllText(file);
            // Class blocks: from each class declaration to the next one.
            var classes = Regex.Matches(text,
                @"class\s+(\w+)\s*:\s*([^{]+)\{");
            for (var i = 0; i < classes.Count; i++)
            {
                var bases = classes[i].Groups[2].Value;
                if (!Regex.IsMatch(bases, @"\bRptBase\b")) continue;
                var start = classes[i].Index;
                var end = i + 1 < classes.Count ? classes[i + 1].Index : text.Length;
                var block = text.Substring(start, end - start);
                if (block.Contains("ScheduleTintName"))
                    offenders.Add($"{Path.GetFileName(file)}:{classes[i].Groups[1].Value}");
            }
        }
        Assert.True(offenders.Count == 0,
            "RptBase subclasses overriding the family tint: " + string.Join(", ", offenders));
    }

    [Fact]
    public void VoucherWindowsDeclareEssentialActions()
    {
        var root = FindRepoRoot();
        foreach (var file in new[] { "JrnWin.cs", "CshWin.cs", "ChqWin.cs" })
        {
            var text = File.ReadAllText(Path.Combine(root, "app", "Views", file));
            Assert.Contains("EssentialActionKeys", text);
            Assert.Contains("\"Common.New\"", text);
            Assert.Contains("\"Common.Save\"", text);
            Assert.Contains("\"Invoice.Print\"", text);
        }
    }

    // Owner rule (2026-12-11): every card carries the serial
    // navigator/search-only number bar with a last+1 preview on a
    // new card, like the material/account/category/warehouse cards.
    // The code-built cards must wire the central BaseWin navigator
    // (which builds the shared CreateRecordNumberBar strip) rather
    // than copying arrows locally, refresh it on New/Load/Save, and
    // keep the localization refresh from overwriting the chevrons.
    [Fact]
    public void CodeBuiltCardsHaveSerialNavigator()
    {
        var root = FindRepoRoot();
        var cards = new[]
        {
            ("CstCard.cs", "CreateCardNavigator<Party>"),
            ("BnkCard.cs", "CreateCardNavigator<Bank>"),
            ("CcCard.cs", "CreateCardNavigator<CostCenter>"),
            ("CurCard.cs", "CreateCardNavigator<Currency>"),
            ("RepCard.cs", "CreateCardNavigator<SalesRep>")
        };
        foreach (var (file, wiring) in cards)
        {
            var text = File.ReadAllText(Path.Combine(root, "app", "Views", file));
            Assert.Contains(wiring, text);
            Assert.Contains("DockPanel.SetDock(_nav.Bar, Dock.Top)", text);
            // Refresh on open/New, show, and save keeps the serial
            // (loaded position or last+1 preview) truthful.
            Assert.True(Regex.Matches(text, @"_nav\?\.RefreshAsync\(\)").Count >= 4,
                $"{file}: navigator refresh missing on a New/Load/Save path");
            Assert.Contains("NavArrowOffset(bKey) is null", text);
            // No locally copied arrow strip: the central bar owns it.
            Assert.DoesNotContain("CreateNavArrowButton", text);
            Assert.DoesNotContain("AttachSerialSearch", text);
        }

        // Assets, projects and employees carry the same central
        // bar (they were the remaining cards without one): wired
        // through CreateCardNavigator, docked at the top, refreshed
        // on refresh/select/new, list kept in code order so the
        // serial position matches the visible rows.
        foreach (var (file, wiring) in new[]
        {
            ("AssetWin.cs", "CreateCardNavigator<FixedAsset>"),
            ("ProjWin.cs", "CreateCardNavigator<Project>"),
            ("HrEmW.cs", "CreateCardNavigator<HrEmployee>")
        })
        {
            var text = File.ReadAllText(Path.Combine(root, "app", "Views", file));
            Assert.Contains(wiring, text);
            Assert.Contains("DockPanel.SetDock(_nav.Bar, Dock.Top)", text);
            Assert.True(Regex.Matches(text, @"_nav\?\.RefreshAsync\(\)").Count >= 3,
                $"{file}: navigator refresh missing on a Refresh/Select/New path");
            Assert.DoesNotContain("CreateNavArrowButton", text);
            Assert.DoesNotContain("AttachSerialSearch", text);
        }

        // Normalize line endings: a Windows checkout (autocrlf)
        // reads back CRLF, which must not fail the multi-line
        // wiring assertion below.
        var baseWin = File.ReadAllText(Path.Combine(root, "app", "Views", "BaseWin.cs"))
            .Replace("\r\n", "\n");
        Assert.Contains("CreateRecordNumberBar(\n                _serialBox,", baseWin);
        Assert.Contains("ResolveSerialNavigationTarget(index, rows.Count, offset)", baseWin);
        Assert.Contains("ResolveNextSerialNumber(", baseWin);
        Assert.Contains("ErrorCodes.NavigationFailed", baseWin);
        Assert.Contains("T(\"RecordNavigation.NotFound\")", baseWin);
    }

    [Fact]
    public void CardSerialIndex_LoadedPositionOrNewPastLast()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var rows = new[] { (Id: a, Code: "A1"), (Id: b, Code: "B2") };
        Assert.Equal(0, BaseWin.ResolveCardSerialIndex(rows, a, r => r.Id));
        Assert.Equal(1, BaseWin.ResolveCardSerialIndex(rows, b, r => r.Id));
        // New card (nothing loaded) sits past the last record, so the
        // bar previews last + 1 and Previous reaches the last record.
        Assert.Equal(2, BaseWin.ResolveCardSerialIndex(rows, null, r => r.Id));
        Assert.Equal(2, BaseWin.ResolveCardSerialIndex(rows, Guid.NewGuid(), r => r.Id));
        Assert.Equal(0, BaseWin.ResolveCardSerialIndex(
            Array.Empty<(Guid Id, string Code)>(), null, r => r.Id));
    }

    [Fact]
    public void CardSerialSearch_TypedPositionOrCodeFetches()
    {
        var rows = new[]
        {
            (Id: Guid.NewGuid(), Code: "USD"),
            (Id: Guid.NewGuid(), Code: "99"),
            (Id: Guid.NewGuid(), Code: "SAR")
        };
        // The displayed serial is the one-based position in code order.
        Assert.Equal(0, BaseWin.FindCardSerialIndex(rows, "1", r => r.Code));
        Assert.Equal(2, BaseWin.FindCardSerialIndex(rows, "3", r => r.Code));
        // Arabic-Indic digits normalize to Western before searching.
        Assert.Equal(1, BaseWin.FindCardSerialIndex(rows, "\u0662", r => r.Code));
        // An exact code fetches too, case-insensitively; a numeric
        // code outside the position range still resolves by code.
        Assert.Equal(0, BaseWin.FindCardSerialIndex(rows, "usd", r => r.Code));
        Assert.Equal(1, BaseWin.FindCardSerialIndex(rows, "99", r => r.Code));
        Assert.Equal(-1, BaseWin.FindCardSerialIndex(rows, "EUR", r => r.Code));
        Assert.Equal(-1, BaseWin.FindCardSerialIndex(rows, " ", r => r.Code));
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
