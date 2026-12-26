using System;
using System.IO;
using ShouTech.App.Services;
using ShouTech.App.Views;
using Xunit;

namespace Kern.Tests;

/// <summary>Button-fit guards (owner live defects 2026-12-18):
/// DatWin top three buttons' height was disproportionate to the
/// Arabic text inside and part of the text was clipped. Rule:
/// central button height is a MINIMUM (MinHeight ControlHeight)
/// with vertical padding, so Arabic glyphs/wrapped labels grow
/// the button instead of clipping; card buttons with wrapped
/// title+description use MinHeight, never a fixed Height.</summary>
public sealed class BtnFitT
{
    [Fact]
    public void CentralButtonHeightIsMinimumWithVerticalPadding()
    {
        var xaml = Read("app", "Themes", "VisuId.xaml");
        var start = xaml.IndexOf("x:Key=\"VisuButtonStyle\"", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var segment = xaml.Substring(start, Math.Min(700, xaml.Length - start));
        Assert.Contains("Property=\"MinHeight\"", segment, StringComparison.Ordinal);
        Assert.DoesNotContain("Property=\"Height\"", segment, StringComparison.Ordinal);
        Assert.Contains("Value=\"14,1\"", segment, StringComparison.Ordinal);
    }

    [Fact]
    public void DatWinButtonsGrowWithWrappedText()
    {
        // Owner redesign 2026-12-23 removed the mode cards; the
        // Import/Export buttons keep central fit-to-text sizing:
        // no fixed button Height anywhere in the window.
        var xaml = Read("app", "Views", "DatWin.xaml");
        Assert.DoesNotContain("ImportCardButton", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"ImportButton\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"ExportButton\"", xaml, StringComparison.Ordinal);
    }


    [Fact]
    public void UiScaleNeverCrushesButtonGeometry()
    {
        // Root cause of DatWin clipping: UiScaleSvc set local
        // Height/MinHeight/Padding on every ButtonBase, beating all
        // styles and crushing wrapped Arabic card text to 32px.
        var code = Read("app", "SvcApp", "UiScaleSvc.cs");
        Assert.DoesNotContain("button.Height =", code, StringComparison.Ordinal);
        Assert.DoesNotContain("button.Padding =", code, StringComparison.Ordinal);
        Assert.Contains("button.TemplatedParent != null", code, StringComparison.Ordinal);
        var app = Read("App.xaml");
        Assert.DoesNotContain(
            "Property=\"Height\" Value=\"{DynamicResource PrimaryButtonHeight}\"",
            app, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "Property=\"Height\" Value=\"{DynamicResource SecondaryButtonHeight}\"",
            app, StringComparison.Ordinal);
    }


    [Fact]
    public void UiScaleNeverStampsFieldHeightAndTaxSvcHasNoDroppedItemColumns()
    {
        // Arabic FieldHeight token was defeated by UiScale local
        // Height=22; TaxSvc.MatchItem queried dropped items columns
        // (name_en/name_print_*) and silently never matched typed
        // item names (acceptance audit 2026-12-18).
        var scale = Read("app", "SvcApp", "UiScaleSvc.cs");
        Assert.DoesNotContain(
            "element.Height = UiScaleMetrics.FieldHeight(font)",
            scale, StringComparison.Ordinal);
        var tax = Read("app", "SvcApp", "TaxSvc.cs");
        Assert.DoesNotContain("name_print_ar", tax, StringComparison.Ordinal);
        Assert.DoesNotContain("name_print_en", tax, StringComparison.Ordinal);
        var itemsPart = tax.Substring(tax.IndexOf("ResolveItem(", StringComparison.Ordinal));
        Assert.DoesNotContain("name_en", itemsPart, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Save", "Save", true)]
    [InlineData("Design", "Design", true)]
    [InlineData("More", "More", true)]
    [InlineData("Close", "Close", true)]
    [InlineData("Refresh", "Refresh", true)]
    [InlineData("+", null, false)]
    [InlineData("<", null, false)]
    [InlineData("\uE72C", "Refresh", false)]
    [InlineData("First", "First", false)]
    [InlineData("", "Save", false)]
    [InlineData(null, "Save", false)]
    public void SizableButtonText(string? text, string? segment, bool expected)
        => Assert.Equal(expected, BaseWin.IsSizableButtonText(text, segment));

    [Fact]
    public void SizingRunsAfterOverflowAndOnLanguageChange()
    {
        var code = Read("app", "Views", "BaseWin.cs");
        var load = code.IndexOf("ApplyButtonMinimum();", StringComparison.Ordinal);
        var size = code.IndexOf("ApplyButtonSizing();", load, StringComparison.Ordinal);
        Assert.True(load >= 0 && size > load);
        Assert.Contains("FixedSizeButton", code);
        Assert.Contains("button.Width <= 48", code);
        // Language handler re-averages widths and state colors.
        var lang = code.Substring(code.IndexOf("HookLanguageChanged", StringComparison.Ordinal));
        Assert.Contains("ApplyButtonSizing();", lang);
        Assert.Contains("ApplyMainButtonStates(CollectMainButtons());", lang);
    }

    [Fact]
    public void NoLocalButtonPaddingOverrideInViews()
    {
        // Local Padding(14,0,14,0) defeated the central 14,4 button
        // padding (Arabic vertical room); the implicit Button style
        // supplies it, so no view may re-stamp the flat padding.
        var root = FindRepoRoot();
        foreach (var file in Directory.GetFiles(
                     Path.Combine(root, "app", "Views"), "*.cs"))
            Assert.DoesNotContain("Thickness(14, 0, 14, 0)",
                File.ReadAllText(file), StringComparison.Ordinal);
    }

    [Fact]
    public void ArabicFieldAliasesAndGridRow()
    {
        var shell = Read("app", "SvcApp", "ShellContext.cs");
        Assert.Contains(
            "window.Resources[\"AppTextInputHeight\"] = arabic ? 24d : 22d;", shell);
        Assert.Contains(
            "window.Resources[\"AppComboBoxHeight\"] = arabic ? 24d : 22d;", shell);
        Assert.Contains(
            "window.Resources[\"FieldHeight\"] = arabic ? 24d : 22d;", shell);
        Assert.Contains(
            "window.Resources[\"TableRowHeight\"] = arabic ? 24d : 22d;", shell);
        Assert.Contains(
            "window.Resources[\"TableHeaderHeight\"] = arabic ? 24d : 22d;", shell);
        Assert.Equal(24, UiScaleMetrics.GridRowHeight(11, arabic: true));
        Assert.Equal(22, UiScaleMetrics.GridRowHeight(11, arabic: false));
        Assert.Equal(24, UiScaleMetrics.GridHeaderHeight(11, arabic: true));
        Assert.Equal(22, UiScaleMetrics.GridHeaderHeight(11, arabic: false));
        Assert.True(UiScaleMetrics.GridRowHeight(20, arabic: true) > 24);
        var scale = Read("app", "SvcApp", "UiScaleSvc.cs");
        Assert.Contains("GridRowHeight(gridFont, arabic)", scale);
        Assert.Contains("GridRowHeight(parentGrid.FontSize, arabic)", scale);
    }

    [Fact]
    public void FieldHeightIsDynamicMeasuredMinimumNotFixed()
    {
        // Owner 2026-12-25: height suits the text inside — measured
        // from the real font/language, minimum only, never a fixed
        // Height that clips Arabic glyphs; startup windows must not
        // pin the static 22 token.
        var scale = Read("app", "SvcApp", "UiScaleSvc.cs");
        Assert.Contains("MeasuredTextHeight", scale);
        Assert.Contains("FormattedText", scale);
        Assert.Contains("ArabicSample", scale);
        var shell = Read("app", "SvcApp", "ShellContext.cs");
        Assert.Contains(
            "window.Resources[\"StartupFieldHeight\"] = arabic ? 24d : 22d;", shell);
        Assert.Contains("remeasureFields", shell);
        foreach (var view in new[] { "ComWin.xaml", "LogWin.xaml", "Lang.xaml",
                     "MatCard.xaml", "ClsWin.xaml", "StpWiz.xaml" })
        {
            var xaml = Read("app", "Views", view);
            Assert.DoesNotContain("{StaticResource FieldHeight}", xaml);
            Assert.DoesNotContain("{StaticResource StartupFieldHeight}", xaml);
        }
        // Menu bar larger than ribbon: UiScale must not flatten
        // ribbon tab captions to the ribbon command font.
        Assert.Contains("RibbonTabHeader", scale);
        Assert.Contains("MenuBarFontSize", scale);
        // Options -> Font carries a dedicated menu-bar size field
        // (owner 2026-12-26) and the central pass publishes the
        // effective size to the MenuFontSize resource the ribbon
        // tab captions bind.
        var optWin = Read("app", "Views", "OptWin.cs");
        Assert.Contains("Options.MenuFontSize", optWin);
        Assert.Contains("_txtMenuFontSize", optWin);
        Assert.Contains("appResources[\"MenuFontSize\"]", scale);
        var shRibn = Read("app", "Themes", "ShRibn.xaml");
        Assert.Contains("{DynamicResource MenuFontSize}", shRibn);
        var visu = Read("app", "SvcApp", "VisuId.cs");
        Assert.DoesNotContain("new Thickness(10, 2, 10, 2)", visu);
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
