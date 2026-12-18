using System;
using System.Linq;
using System.Text.Json;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using ShouTech.App.Views;
using Xunit;

namespace Kern.Tests;

// Startup company choice (owner decision 2026-12-01): the company
// window stays at startup so the user picks; auto-opening the most
// recent company is an explicit Options choice only. Legacy
// preference files stored the old default (on) on every save, so
// they must migrate to off without the user touching Options,
// while a choice saved at the current prefs version is honored.
public class UsrPrefTests
{
    [Theory]
    [InlineData(false, "en", "ar", "ar")]
    [InlineData(true, "fr", "ar", "fr")]
    [InlineData(false, "en", "fr", "fr")]
    public void FirstRunLanguage_UsesConfiguredDefaultUnlessUserChose(
        bool hasExplicitPreference, string savedLanguage, string configuredDefault, string expected)
    {
        Assert.Equal(expected, LangDirSv.ResolveStartupLanguageCode(
            hasExplicitPreference, savedLanguage, configuredDefault));
    }

    [Theory]
    [InlineData("ar-SA", "en", "fr", "ar")]
    [InlineData(null, "fr-CA", "ar", "fr")]
    [InlineData(null, null, "tr-TR", "tr")]
    [InlineData(null, null, null, "en")]
    public void LanguageDirection_UsesOneOrderedLanguageSource(
        string? liveLanguage, string? commandedLanguage, string? preferenceLanguage, string expected)
    {
        Assert.Equal(expected, LangDirSv.ResolveLanguageCode(
            liveLanguage, commandedLanguage, preferenceLanguage));
    }

    [Theory]
    [InlineData("ar", true)]
    [InlineData("fr", true)]
    [InlineData("en", false)]
    public void Normalize_PreservesLegacyNonDefaultLanguageAsExplicitChoice(string language, bool expected)
    {
        var prefs = FromJson($"{{\"Lang\":\"{language}\",\"LangSet\":false}}");
        Assert.Equal(expected, prefs.LangSet);
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static UsrPref FromJson(string json)
    {
        var prefs = JsonSerializer.Deserialize<UsrPref>(json, JsonOptions);
        Assert.NotNull(prefs);
        prefs!.Normalize();
        return prefs;
    }

    [Fact]
    public void CompanyDatabasePreference_StoresOnlyCompanyAndProvider()
    {
        var prefs = new UsrPref();
        prefs.SetCompanyDatabasePreference("  017  ", "npgsql");

        var saved = Assert.Single(prefs.CompanyDatabases);
        Assert.Equal("017", saved.CompanyCode);
        Assert.Equal("PostgreSQL", saved.Provider);

        using var document = JsonDocument.Parse(JsonSerializer.Serialize(prefs, JsonOptions));
        var savedPreference = Assert.Single(
            document.RootElement.GetProperty("CompanyDatabases").EnumerateArray());
        var propertyNames = savedPreference.EnumerateObject()
            .Select(property => property.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(new[] { "CompanyCode", "Provider", "SavedAtUtc" }, propertyNames);
        Assert.Equal("017", savedPreference.GetProperty("CompanyCode").GetString());
        Assert.Equal("PostgreSQL", savedPreference.GetProperty("Provider").GetString());
    }

    [Fact]
    public void CompanyDatabasePreference_RejectsUnsupportedProvider()
    {
        var prefs = new UsrPref();
        Assert.Throws<ArgumentException>(() =>
            prefs.SetCompanyDatabasePreference("017", "unknown"));
        Assert.Empty(prefs.CompanyDatabases);
    }

    [Fact]
    public void CompanyDatabasePreference_NormalizeDropsInvalidAndDeduplicates()
    {
        var prefs = FromJson("""
            {
              "CompanyDatabases": [
                { "CompanyCode": "017", "Provider": "SQLite" },
                { "CompanyCode": "017", "Provider": "PostgreSQL" },
                { "CompanyCode": "018", "Provider": "unknown" }
              ]
            }
            """);

        var saved = Assert.Single(prefs.CompanyDatabases);
        Assert.Equal("017", saved.CompanyCode);
        Assert.Equal("PostgreSQL", saved.Provider);
    }

    [Fact]
    public void FreshDefaults_CompanyWindowStaysForChoice()
    {
        var prefs = new UsrPref();
        prefs.Normalize();

        Assert.False(prefs.AutoOpenLastCompany);
        Assert.True(prefs.PrefsVersion >= 1);
    }

    [Fact]
    public void LegacySavedTrue_FromOldDefault_MigratesToOff()
    {
        // A pre-versioning file: AutoOpenLastCompany was written by
        // every save under the old default (on).
        var prefs = FromJson("""{"AutoOpenLastCompany":true}""");

        Assert.False(prefs.AutoOpenLastCompany);
        Assert.True(prefs.PrefsVersion >= 1);
    }

    [Fact]
    public void ExplicitCurrentVersionTrue_IsHonored()
    {
        var prefs = FromJson("""{"AutoOpenLastCompany":true,"PrefsVersion":1}""");

        Assert.True(prefs.AutoOpenLastCompany);
    }

    [Fact]
    public void ExplicitCurrentVersionFalse_StaysOff()
    {
        var prefs = FromJson("""{"AutoOpenLastCompany":false,"PrefsVersion":1}""");

        Assert.False(prefs.AutoOpenLastCompany);
    }

    [Fact]
    public void OptionsChoice_RoundTripsThroughSaveFormat()
    {
        // The Options save path: load (migrates), set the checkbox
        // value, serialize; the next load must keep the choice.
        var prefs = FromJson("""{"AutoOpenLastCompany":true}""");
        Assert.False(prefs.AutoOpenLastCompany);

        prefs.AutoOpenLastCompany = true;
        var saved = JsonSerializer.Serialize(prefs, JsonOptions);
        var reloaded = FromJson(saved);

        Assert.True(reloaded.AutoOpenLastCompany);
    }

    [Fact]
    public void AutoOpenDecision_OnlyStartupWithRecentCompany()
    {
        Assert.True(ComWin.CanAutoOpenLastCompany(ComWinMode.Startup, 2, 1));
        Assert.False(ComWin.CanAutoOpenLastCompany(ComWinMode.Startup, 0, 1));
        Assert.False(ComWin.CanAutoOpenLastCompany(ComWinMode.Startup, 2, 0));
        Assert.False(ComWin.CanAutoOpenLastCompany(ComWinMode.Management, 2, 1));
    }
}
