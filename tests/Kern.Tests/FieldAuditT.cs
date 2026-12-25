using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

/// <summary>All-window field audit guards (owner 2026-12-25):
/// every label/header/title/filter key resolves in all four
/// catalogs (no raw Reports.Filter.* on screen), field/table
/// heights are 24 Arabic / 22 other at 11pt and dynamic, the
/// combo template reserves its chevron column so the editable
/// text never covers the toggle (combos that did not open), and
/// report from/to dates stack in one pair column with widths
/// fitted to their text.</summary>
public sealed class FieldAuditT
{
    [Fact]
    public void HeightsAre24Arabic22OtherDynamic()
    {
        Assert.Equal(24, UiScaleMetrics.FieldHeight(11, arabic: true));
        Assert.Equal(22, UiScaleMetrics.FieldHeight(11, arabic: false));
        Assert.Equal(24, UiScaleMetrics.GridRowHeight(11, arabic: true));
        Assert.Equal(22, UiScaleMetrics.GridRowHeight(11, arabic: false));
        Assert.Equal(24, UiScaleMetrics.GridHeaderHeight(11, arabic: true));
        Assert.Equal(22, UiScaleMetrics.GridHeaderHeight(11, arabic: false));
        Assert.True(UiScaleMetrics.FieldHeight(16, arabic: true)
            > UiScaleMetrics.FieldHeight(11, arabic: true));
    }

    [Fact]
    public void ComboTemplateReservesChevronColumn()
    {
        var xaml = Read("app", "Themes", "VisuId.xaml");
        Assert.Contains("Grid.ColumnSpan=\"2\"", xaml, StringComparison.Ordinal);
        var editable = xaml.IndexOf("PART_EditableTextBox", StringComparison.Ordinal);
        Assert.True(editable > 0);
        Assert.Contains("Grid.Column=\"0\"",
            xaml.Substring(Math.Max(0, editable - 200), 200),
            StringComparison.Ordinal);
    }

    [Fact]
    public void ReportDatesStackAndWidthsFitText()
    {
        var src = Read("app", "Views", "RptBase.cs");
        Assert.Contains("AddFilterFields", src, StringComparison.Ordinal);
        Assert.Contains("occupied.Add((row + 1, pair))", src, StringComparison.Ordinal);
        Assert.Contains("input.Width = FitWidth(flt, input)", src, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryFieldKeyResolvesInAllCatalogs()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(
                     Path.Combine(FindRepoRoot(), "app"), "*.cs",
                     SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            foreach (Match m in Regex.Matches(text,
                         "(?:LabelTextKey|HeaderTextKey|TitleTextKey|TabTextKey)\\s*=\\s*\"([^\"]+)\""))
                keys.Add(m.Groups[1].Value);
            foreach (Match m in Regex.Matches(text, "\"(Reports\\.[A-Za-z0-9_.]+)\""))
                keys.Add(m.Groups[1].Value);
        }
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            var flat = new HashSet<string>(StringComparer.Ordinal);
            using var doc = JsonDocument.Parse(
                Read("app", "Resources", "Lang", lang + ".json"));
            Flatten(doc.RootElement, "", flat);
            var missing = keys.Where(k => !flat.Contains(k)).ToList();
            Assert.True(missing.Count == 0,
                lang + " missing: " + string.Join(", ", missing));
        }
    }

    private static void Flatten(JsonElement el, string prefix, HashSet<string> into)
    {
        if (el.ValueKind != JsonValueKind.Object)
        {
            into.Add(prefix);
            return;
        }
        foreach (var prop in el.EnumerateObject())
            Flatten(prop.Value,
                prefix.Length == 0 ? prop.Name : prefix + "." + prop.Name, into);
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
