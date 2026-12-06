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
    public void AutoOpenDecision_OnlyStartupWithRecentCompany()
    {
        Assert.True(ComWin.CanAutoOpenLastCompany(ComWinMode.Startup, 2, 1));
        Assert.False(ComWin.CanAutoOpenLastCompany(ComWinMode.Startup, 0, 1));
        Assert.False(ComWin.CanAutoOpenLastCompany(ComWinMode.Startup, 2, 0));
        Assert.False(ComWin.CanAutoOpenLastCompany(ComWinMode.Management, 2, 1));
    }
}
