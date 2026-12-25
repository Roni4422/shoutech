using System;
using System.Text.Json;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

public sealed class UiScaleMetricsT
{
    [Theory]
    [InlineData(10, 21, 19, 21, 25)]
    [InlineData(11, 22, 20, 22, 25)]
    [InlineData(13, 25, 23, 25, 29)]
    [InlineData(16, 29, 27, 29, 35)]
    [InlineData(18, 32, 29, 32, 39)]
    [InlineData(20, 35, 32, 35, 43)]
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
        // Owner 2026-12-25: dynamic height suits the text —
        // Arabic 28 / non-Arabic 25 at 11pt, growing with font.
        Assert.Equal(28, UiScaleMetrics.ButtonHeight(11, arabic: true));
        Assert.Equal(25, UiScaleMetrics.ButtonHeight(11, arabic: false));
        Assert.Equal(28, UiScaleMetrics.FieldHeight(11, arabic: true));
        Assert.Equal(25, UiScaleMetrics.FieldHeight(11, arabic: false));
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
