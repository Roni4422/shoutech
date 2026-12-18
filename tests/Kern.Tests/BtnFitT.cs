using System;
using System.IO;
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
        Assert.Contains("Value=\"14,4\"", segment, StringComparison.Ordinal);
    }

    [Fact]
    public void DatWinModeCardsGrowWithWrappedText()
    {
        var xaml = Read("app", "Views", "DatWin.xaml");
        Assert.DoesNotContain(" Height=\"78\"", xaml, StringComparison.Ordinal);
        Assert.Contains("MinHeight=\"78\"", xaml, StringComparison.Ordinal);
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
        // Arabic FieldHeight=24 token was defeated by UiScale local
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
        var itemsPart = tax.Substring(tax.IndexOf("public static (long? Id", StringComparison.Ordinal));
        Assert.DoesNotContain("name_en", itemsPart, StringComparison.Ordinal);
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
