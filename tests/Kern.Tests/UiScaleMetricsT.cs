using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Text.Json;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

public sealed class UiScaleMetricsT
{
    [Theory]
    [InlineData(10, 22, 22, 22, 22)]
    [InlineData(11, 22, 22, 22, 22)]
    [InlineData(13, 25, 25, 25, 25)]
    [InlineData(16, 29, 29, 29, 29)]
    [InlineData(18, 32, 32, 32, 32)]
    [InlineData(20, 35, 35, 35, 35)]
    public void Compact_metrics_scale_with_font_without_large_padding(
        double font,
        double field,
        double row,
        double header,
        double button)
    {
        Assert.Equal(field, UiScaleMetrics.FieldHeight(font));
        Assert.Equal(row, UiScaleMetrics.GridRowHeight(font));
        Assert.Equal(header, UiScaleMetrics.GridHeaderHeight(font));
        Assert.Equal(button, UiScaleMetrics.ButtonHeight(font));
        // Owner 2026-12-25 (final): fields, buttons and table
        // rows/headers share the dynamic base — Arabic 24 /
        // non-Arabic 22 at 11pt, growing with font/language.
        Assert.Equal(24, UiScaleMetrics.ButtonHeight(11, arabic: true));
        Assert.Equal(22, UiScaleMetrics.ButtonHeight(11, arabic: false));
        Assert.Equal(24, UiScaleMetrics.FieldHeight(11, arabic: true));
        Assert.Equal(22, UiScaleMetrics.FieldHeight(11, arabic: false));
        Assert.Equal(22, UiScaleMetrics.GridRowHeight(11, arabic: true));
        Assert.Equal(22, UiScaleMetrics.GridRowHeight(11, arabic: false));
        Assert.Equal(22, UiScaleMetrics.GridHeaderHeight(11, arabic: true));
        Assert.Equal(22, UiScaleMetrics.GridHeaderHeight(11, arabic: false));
        Assert.True(UiScaleMetrics.GridRowHeight(13, arabic: true) > 22);
        Assert.True(UiScaleMetrics.GridHeaderHeight(13, arabic: false) > 22);
        // Menu bar default larger than ribbon (owner 2026-12-25):
        // unset preference means ribbon + 3.
        Assert.Equal(14, UiScaleMetrics.MenuBarFontSize(11, null));
        Assert.True(UiScaleMetrics.MenuBarFontSize(13, null) > 13);
        // An explicit Options -> Font menu-bar size wins exactly,
        // smaller or larger (owner 2026-12-26: 14 too large, must
        // be reducible alone from Options).
        Assert.Equal(12, UiScaleMetrics.MenuBarFontSize(11, 12));
        Assert.Equal(11, UiScaleMetrics.MenuBarFontSize(11, 11));
        Assert.Equal(16, UiScaleMetrics.MenuBarFontSize(11, 16));
        Assert.Equal(10, UiScaleMetrics.MenuBarFontSize(11, 8));
        Assert.Equal(20, UiScaleMetrics.MenuBarFontSize(11, 24));
        Assert.True(UiScaleMetrics.FieldHeight(13, arabic: true)
            > UiScaleMetrics.FieldHeight(11, arabic: true));
        Assert.True(UiScaleMetrics.FieldHeight(16, arabic: false)
            > UiScaleMetrics.FieldHeight(11, arabic: false));
        Assert.True(UiScaleMetrics.FieldHeight(13, arabic: true)
            > UiScaleMetrics.FieldHeight(13, arabic: false));
    }

    [Theory]
    [InlineData(11, 36)]
    [InlineData(13, 39)]
    [InlineData(16, 43)]
    [InlineData(20, 49)]
    public void Multiline_fields_keep_their_extra_lines_without_excessive_growth(double font, double height)
    {
        Assert.Equal(height, UiScaleMetrics.MultilineFieldHeight(font));
    }

    [Fact]
    public void Font_sizes_are_bounded_and_inherit_global_size()
    {
        var sizes = new UiFontSizes();

        Assert.Equal(13d, sizes.GetValue(UiFontScope.Fields, 13));
        sizes.SetValue(UiFontScope.Fields, 24);
        Assert.Equal(20d, sizes.GetValue(UiFontScope.Fields, 13));
        sizes.SetValue(UiFontScope.GridCells, 8);
        Assert.Equal(10d, sizes.GetValue(UiFontScope.GridCells, 13));
    }

    [Fact]
    public void Per_area_preferences_round_trip_and_legacy_defaults_inherit_global()
    {
        var original = new UiFontSizes { Fields = 16, GridCells = 18, Buttons = 13 };
        var json = JsonSerializer.Serialize(original);
        var restored = JsonSerializer.Deserialize<UiFontSizes>(json);

        Assert.NotNull(restored);
        Assert.Equal(16d, restored.Fields);
        Assert.Equal(18d, restored.GridCells);
        Assert.Equal(13d, restored.Buttons);

        var legacy = JsonSerializer.Deserialize<UiFontSizes>("{}");
        Assert.NotNull(legacy);
        Assert.Equal(11d, legacy.GetValue(UiFontScope.Fields, 11));
    }

    [Fact]
    public void Legacy_font_default_migrates_without_resetting_newer_toolbar_choices()
    {
        var preferences = new UsrPref
        {
            PrefsVersion = 3,
            FontSize = 13,
            ShowToolBar = true
        };

        preferences.Normalize();

        Assert.Equal(11d, preferences.FontSize);
        Assert.True(preferences.ShowToolBar);
        Assert.Equal(4, preferences.PrefsVersion);
    }

    [Fact]
    public void Every_metric_is_monotonic_for_supported_font_sizes()
    {
        var values = new[] { 10d, 11d, 13d, 16d, 18d, 20d };

        AssertMonotonic(values, f => UiScaleMetrics.FieldHeight(f));
        AssertMonotonic(values, UiScaleMetrics.GridRowHeight);
        AssertMonotonic(values, UiScaleMetrics.GridHeaderHeight);
        AssertMonotonic(values, f => UiScaleMetrics.ButtonHeight(f));
    }

    private static void AssertMonotonic(double[] values, Func<double, double> metric)
    {
        for (var i = 1; i < values.Length; i++)
            Assert.True(metric(values[i]) >= metric(values[i - 1]));
    }
}

public sealed class FieldAuditT
{
    [Fact]
    public void HeightsAre24Arabic22OtherDynamic()
    {
        Assert.Equal(24, UiScaleMetrics.FieldHeight(11, arabic: true));
        Assert.Equal(22, UiScaleMetrics.FieldHeight(11, arabic: false));
        Assert.Equal(22, UiScaleMetrics.GridRowHeight(11, arabic: true));
        Assert.Equal(22, UiScaleMetrics.GridRowHeight(11, arabic: false));
        Assert.Equal(22, UiScaleMetrics.GridHeaderHeight(11, arabic: true));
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
            xaml.Substring(editable, Math.Min(300, xaml.Length - editable)),
            StringComparison.Ordinal);
    }

    [Fact]
    public void ReportDatesStackAndWidthsFitText()
    {
        var src = Read("app", "Views", "RptBase.cs");
        Assert.Contains("AddFilterFields", src, StringComparison.Ordinal);
        Assert.Contains("occupied.Add((row + 1, pair))", src, StringComparison.Ordinal);
        Assert.Contains("input.MinWidth = 104", src, StringComparison.Ordinal);
        Assert.Contains("input.Width = double.NaN", src, StringComparison.Ordinal);
        Assert.Contains("occupied.Add((row + 1, pair))", src, StringComparison.Ordinal);
        Assert.DoesNotContain("FitWidth(flt, input)", src, StringComparison.Ordinal);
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
            // Dynamic prefixes ("Reports.Section." + name,
            // "Reports.VchMon.Chk" + check) resolve through the
            // catalog keys carrying that prefix.
            var missing = keys
                .Where(k => !flat.Contains(k)
                    && !flat.Any(f => f.StartsWith(k, StringComparison.Ordinal)))
                .ToList();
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
