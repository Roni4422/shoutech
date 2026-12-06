using System;
using System.Text.Json;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

public sealed class UiScaleMetricsT
{
    [Theory]
    [InlineData(10, 21, 19, 21, 31)]
    [InlineData(11, 22, 20, 22, 32)]
    [InlineData(13, 25, 23, 25, 35)]
    [InlineData(16, 29, 27, 29, 39)]
    [InlineData(18, 32, 29, 32, 41)]
    [InlineData(20, 35, 32, 35, 44)]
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

        AssertMonotonic(values, UiScaleMetrics.FieldHeight);
        AssertMonotonic(values, UiScaleMetrics.GridRowHeight);
        AssertMonotonic(values, UiScaleMetrics.GridHeaderHeight);
        AssertMonotonic(values, UiScaleMetrics.ButtonHeight);
    }

    private static void AssertMonotonic(double[] values, Func<double, double> metric)
    {
        for (var i = 1; i < values.Length; i++)
            Assert.True(metric(values[i]) >= metric(values[i - 1]));
    }
}
using System;
using System.Text.Json;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

public sealed class UiScaleMetricsT
{
    [Theory]
    [InlineData(10, 21, 19, 21, 31)]
    [InlineData(11, 22, 20, 22, 32)]
    [InlineData(13, 25, 23, 25, 35)]
    [InlineData(16, 29, 27, 29, 39)]
    [InlineData(18, 32, 29, 32, 41)]
    [InlineData(20, 35, 32, 35, 44)]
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

        AssertMonotonic(values, UiScaleMetrics.FieldHeight);
        AssertMonotonic(values, UiScaleMetrics.GridRowHeight);
        AssertMonotonic(values, UiScaleMetrics.GridHeaderHeight);
        AssertMonotonic(values, UiScaleMetrics.ButtonHeight);
    }

    private static void AssertMonotonic(double[] values, Func<double, double> metric)
    {
        for (var i = 1; i < values.Length; i++)
            Assert.True(metric(values[i]) >= metric(values[i - 1]));
    }
}
