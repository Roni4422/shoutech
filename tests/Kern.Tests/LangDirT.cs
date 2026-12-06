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
}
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
}
