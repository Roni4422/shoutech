using System;
using System.Globalization;
using System.IO;
using ShouTech.App.Services;
using System.Windows;
using Xunit;

namespace Kern.Tests;

public sealed class LanguageDirectionTests
{
    [Theory]
    [InlineData("ar", "ar")]
    [InlineData(" AR-kw ", "ar")]
    [InlineData("fa_IR", "fa")]
    [InlineData("en-US", "en")]
    [InlineData(null, "en")]
    [InlineData("   ", "en")]
    [InlineData("-", "en")]
    public void NormalizeLanguageCodeTrimsAndResolvesLanguageTag(string? input, string expected)
    {
        Assert.Equal(expected, LangDirSv.NormalizeLanguageCode(input));
    }

    [Theory]
    [InlineData("ar", true)]
    [InlineData("ar-KW", true)]
    [InlineData(" AR-kw ", true)]
    [InlineData("fa_IR", true)]
    [InlineData("he-IL", true)]
    [InlineData("en-US", false)]
    [InlineData("fr", false)]
    [InlineData(null, false)]
    public void IsRtlUsesNormalizedLanguageCode(string? input, bool expected)
    {
        Assert.Equal(expected, LangDirSv.IsRtl(input));
    }

    [Theory]
    [InlineData("ar", FlowDirection.RightToLeft)]
    [InlineData("ar-KW", FlowDirection.RightToLeft)]
    [InlineData("en-US", FlowDirection.LeftToRight)]
    [InlineData("fr", FlowDirection.LeftToRight)]
    public void FlowDirectionMatchesNormalizedLanguage(string input, FlowDirection expected)
    {
        Assert.Equal(expected, LangDirSv.GetFlowDirection(input));
    }

    [Fact]
    public void PairedFormLabelsUseTheFieldFacingLogicalEdge()
    {
        Assert.Equal(TextAlignment.Right, LangDirSv.GetFieldLabelTextAlignment());
    }

    [Fact]
    public void LiveCatalogLanguageWinsOverCommandAndSavedPreference()
    {
        Assert.Equal("ar", LangDirSv.ResolveLanguageCode(" AR-kw ", "en", "fr"));
    }

    [Fact]
    public void CommandedLanguageWinsWhenLiveCatalogIsUnavailable()
    {
        Assert.Equal("fr", LangDirSv.ResolveLanguageCode(null, "FR-ca", "en"));
    }

    [Fact]
    public void SavedPreferenceIsUsedWhenLiveAndCommandedLanguagesAreUnavailable()
    {
        Assert.Equal("ar", LangDirSv.ResolveLanguageCode(null, null, "AR_kw"));
    }

    [Fact]
    public void EnglishIsTheFinalLanguageFallback()
    {
        Assert.Equal("en", LangDirSv.ResolveLanguageCode(null, null, null));
    }

    [Fact]
    public void ExplicitFirstRunChoiceWinsOverConfiguredDefault()
    {
        Assert.Equal("fr", LangDirSv.ResolveStartupLanguageCode(true, "fr", "ar"));
    }

    [Fact]
    public void ConfiguredDefaultIsUsedWhenThereIsNoExplicitFirstRunChoice()
    {
        Assert.Equal("ar", LangDirSv.ResolveStartupLanguageCode(false, null, "ar-KW"));
    }

    [Theory]
    [InlineData("ar")]
    [InlineData("ar-EG")]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("tr")]
    public void CultureAlwaysFormatsWesternDigits(string language)
    {
        var culture = LangDirSv.CreateCulture(language);
        Assert.Equal(
            new[] { "0", "1", "2", "3", "4", "5", "6", "7", "8", "9" },
            culture.NumberFormat.NativeDigits);
        Assert.Equal(DigitShapes.None, culture.NumberFormat.DigitSubstitution);
        Assert.Equal("1234567890", 1234567890.ToString(culture));
        Assert.Equal(
            "2026-12-10",
            new DateTime(2026, 12, 10).ToString("yyyy-MM-dd", culture));
        Assert.DoesNotContain(
            1234567890.5m.ToString("N1", culture),
            c => c is >= '\u0660' and <= '\u0669' or >= '\u06F0' and <= '\u06F9');
    }

    // Live freeze 2026-12-31: switching to any non-English
    // language froze the whole program. Guards: all four
    // catalogs ship, re-selecting the active language raises
    // no LanguageChanged (no full-window relayout storm), and
    // a real switch raises it exactly once.
    [Fact]
    public void AllFourLanguageCatalogsShip()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null &&
               !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        foreach (var file in new[] { "Ar.json", "En.json", "Fr.json", "Tr.json" })
        {
            var path = Path.Combine(dir!.FullName, "app", "Resources", "Lang", file);
            Assert.True(File.Exists(path), $"Missing language catalog {file}");
            Assert.True(new FileInfo(path).Length > 100_000,
                $"Language catalog {file} is suspiciously small");
        }
    }

    [Fact]
    public void ReselectingActiveLanguageRaisesNoChangeEvent()
    {
        var loc = new LocSvc();
        var raised = 0;
        loc.LanguageChanged += (_, _) => raised++;

        loc.SetLanguage("en");
        var afterFirst = raised;
        loc.SetLanguage("en");
        Assert.Equal(afterFirst, raised);

        loc.SetLanguage("fr");
        Assert.Equal(afterFirst + 1, raised);
        Assert.Equal("fr", loc.GetCurrentLanguage());
        loc.SetLanguage("fr");
        Assert.Equal(afterFirst + 1, raised);

        loc.SetLanguage("ar");
        Assert.Equal(afterFirst + 2, raised);
        Assert.Equal(FlowDirection.RightToLeft,
            LangDirSv.GetFlowDirection(loc.GetCurrentLanguage()));
        loc.SetLanguage("tr");
        Assert.Equal(FlowDirection.LeftToRight,
            LangDirSv.GetFlowDirection(loc.GetCurrentLanguage()));
    }

    [Fact]
    public void WesternDigitsConvertsStoredArabicIndicDigitsForDisplay()
    {
        Assert.Equal("1 - 1234567890", LangDirSv.WesternDigits("1 - \u0661\u0662\u0663\u0664\u0665\u0666\u0667\u0668\u0669\u0660"));
        Assert.Equal("123", LangDirSv.WesternDigits("\u06F1\u06F2\u06F3"));
        Assert.Equal("", LangDirSv.WesternDigits(null));
    }
}
