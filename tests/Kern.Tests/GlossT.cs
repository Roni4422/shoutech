using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace Kern.Tests;

/// <summary>Glossary guards (functional-gaps stage 2026-12-25): the
/// term ids the window renders and the four language catalogs agree
/// exactly — every id has a non-empty term and definition in
/// en/ar/fr/tr, no catalog term is unreachable, digits stay Western,
/// Arabic text stays out of the window source, and the ribbon entry
/// is routed. Source/JSON only, so it runs in the Linux job too.</summary>
public sealed class GlossT
{
    [Fact]
    public void GlossaryTermsMatchAllFourCatalogs()
    {
        var root = FindRepoRoot();
        var window = File.ReadAllText(
            Path.Combine(root, "app", "Views", "GlossWin.cs"));
        var idsBlock = Regex.Match(window,
            @"TermIds\s*=\s*\{(.*?)\};", RegexOptions.Singleline);
        Assert.True(idsBlock.Success, "TermIds block not found");
        var ids = Regex.Matches(idsBlock.Groups[1].Value, "\"(\\w+)\"")
            .Select(m => m.Groups[1].Value).ToList();
        Assert.True(ids.Count >= 40, $"only {ids.Count} glossary terms");
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());

        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            var path = Path.Combine(root, "app", "Resources", "Lang",
                lang + ".json");
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var glossary = doc.RootElement.GetProperty("Glossary");
            foreach (var uiKey in new[]
                     { "Title", "Search", "Term", "Definition", "Count", "NoMatch" })
                Assert.False(string.IsNullOrWhiteSpace(
                    glossary.GetProperty(uiKey).GetString()),
                    $"{lang}: Glossary.{uiKey} is empty");
            Assert.False(string.IsNullOrWhiteSpace(doc.RootElement
                .GetProperty("Help").GetProperty("Glossary").GetString()),
                $"{lang}: Help.Glossary ribbon label is empty");

            var terms = glossary.GetProperty("Terms");
            var catalogIds = terms.EnumerateObject()
                .Select(p => p.Name).ToList();
            Assert.Equal(
                ids.OrderBy(i => i, StringComparer.Ordinal),
                catalogIds.OrderBy(i => i, StringComparer.Ordinal));
            foreach (var id in ids)
            {
                var entry = terms.GetProperty(id);
                foreach (var field in new[] { "Term", "Def" })
                {
                    var text = entry.GetProperty(field).GetString();
                    Assert.False(string.IsNullOrWhiteSpace(text),
                        $"{lang}: Glossary.Terms.{id}.{field} is empty");
                    Assert.DoesNotContain(text!,
                        c => c is >= '\u0660' and <= '\u0669');
                }
            }
        }
    }

    [Fact]
    public void GlossaryRibbonEntryIsRoutedAndWindowHasNoArabicText()
    {
        var root = FindRepoRoot();
        var xaml = File.ReadAllText(
            Path.Combine(root, "app", "Views", "MWin.xaml"));
        Assert.Contains("loc:LocProps.Key=\"Help.Glossary\"", xaml);
        var nav = File.ReadAllText(
            Path.Combine(root, "app", "SvcApp", "RibbonNav.cs"));
        Assert.Contains("case \"Help.Glossary\": Show(new GlossaryWin()",
            nav);
        var window = File.ReadAllText(
            Path.Combine(root, "app", "Views", "GlossWin.cs"));
        Assert.DoesNotContain(window, c => c is >= '\u0600' and <= '\u06FF');
        // Multi-part any-order search, Close-only reference window.
        Assert.Contains("parts.All(part =>", window);
        Assert.Contains("F2Ui.BottomBar(_closeButton)", window);
    }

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
