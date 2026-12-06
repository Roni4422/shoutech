using System.Text.Json;
using ShouTech.App.Configuration;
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
    public void FontSizes_NormalizeBoundsAndDiscardNonFiniteValues()
    {
        var sizes = new UiFontSizes
        {
            GridCells = 9,
            GridHeaders = 21,
            Fields = double.NaN
        };

        sizes.Normalize();

        Assert.Equal(10, sizes.GridCells);
        Assert.Equal(20, sizes.GridHeaders);
        Assert.Null(sizes.Fields);
    }

    [Fact]
    public void FontSizes_UsesAreaOverrideAndGlobalFallback()
    {
        var sizes = new UiFontSizes { GridCells = 14 };

        Assert.Equal(14, sizes.GetValue(UiFontScope.GridCells, 11));
        Assert.Equal(11, sizes.GetValue(UiFontScope.Fields, 11));
    }

    [Fact]
    public void LegacyPreferences_HideQuickAccessAndMigrateThemeFont()
    {
        var prefs = FromJson("""{"FontSize":13,"ShowToolBar":true}""");

        Assert.False(prefs.ShowToolBar);
        Assert.Equal(11, prefs.FontSize);
        Assert.Equal(4, prefs.PrefsVersion);
    }

    [Fact]
    public void CurrentPreferences_PreserveQuickAccessChoice()
    {
        var prefs = FromJson("""{"FontSize":15,"ShowToolBar":true,"PrefsVersion":4}""");

        Assert.True(prefs.ShowToolBar);
        Assert.Equal(15, prefs.FontSize);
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
