using System;
using System.IO;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// User preferences live in databases, never %local% settings
/// files (Man 2026-12-30): bootstrap preferences in the system
/// database before a company/user is chosen, company+user
/// scoped state in the company database (migration 218) so it
/// travels with the company backup. Legacy files migrate once
/// and are deleted, never archived or written again (owner
/// 2026-12-30: no plaintext settings file remains visible).
/// </summary>
public sealed class PrefDbT : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "shoutech-prefdb-" + Guid.NewGuid().ToString("N"));

    public PrefDbT()
    {
        Directory.CreateDirectory(_dir);
        PrefDb.SystemDbPathOverride = Path.Combine(_dir, "system.db");
    }

    public void Dispose()
    {
        PrefDb.SystemDbPathOverride = null;
        try { Directory.Delete(_dir, recursive: true); }
        catch { /* temp cleanup is best effort */ }
    }

    [Fact]
    public void GlobalPreferencesRoundTripThroughSystemDatabase()
    {
        Assert.Null(PrefDb.GetGlobal("usrpref"));
        PrefDb.SetGlobal("usrpref", "{\"Lang\":\"ar\",\"Theme\":\"Dark\"}");
        Assert.Equal("{\"Lang\":\"ar\",\"Theme\":\"Dark\"}",
            PrefDb.GetGlobal("usrpref"));
        PrefDb.SetGlobal("usrpref", "{\"Lang\":\"en\"}");
        Assert.Equal("{\"Lang\":\"en\"}", PrefDb.GetGlobal("usrpref"));
        PrefDb.DeleteGlobal("usrpref");
        Assert.Null(PrefDb.GetGlobal("usrpref"));
        Assert.True(File.Exists(Path.Combine(_dir, "system.db")));
    }

    [Fact]
    public void LegacyFileMigratesOnceAndIsDeletedNotRewritten()
    {
        var legacy = Path.Combine(_dir, "userprefs.json");
        File.WriteAllText(legacy, "{\"Lang\":\"fr\"}");
        var migrated = PrefDb.MigrateLegacyFile(legacy,
            () => PrefDb.GetGlobal("usrpref"),
            content => PrefDb.SetGlobal("usrpref", content));
        Assert.Equal("{\"Lang\":\"fr\"}", migrated);
        Assert.Equal("{\"Lang\":\"fr\"}", PrefDb.GetGlobal("usrpref"));
        Assert.False(File.Exists(legacy));
        Assert.False(File.Exists(legacy + ".migrated.bak"));

        // Second run: database value wins, nothing re-migrates.
        File.WriteAllText(legacy, "{\"Lang\":\"tr\"}");
        Assert.Null(PrefDb.MigrateLegacyFile(legacy,
            () => PrefDb.GetGlobal("usrpref"),
            content => PrefDb.SetGlobal("usrpref", content)));
        Assert.Equal("{\"Lang\":\"fr\"}", PrefDb.GetGlobal("usrpref"));
        Assert.False(File.Exists(legacy));
        Assert.False(File.Exists(legacy + ".migrated.bak"));
    }

    [Fact]
    public void PreferenceStoresWriteNoLocalSettingsFiles()
    {
        var root = FindRepoRoot();
        foreach (var relative in new[]
                 {
                     "app/UsrPref.cs", "app/SvcApp/WinPref.cs",
                     "app/Views/SerWin.xaml.cs", "app/SvcApp/CshDrS.cs"
                 })
        {
            var source = File.ReadAllText(Path.Combine(root, relative));
            Assert.DoesNotContain("File.WriteAllText", source);
            Assert.Contains("PrefDb.", source);
        }
        var migration = File.ReadAllText(Path.Combine(
            root, "dba", "mig", "sqlite", "sys.sql"));
        Assert.Contains("218_user_preferences.sql", migration);
        Assert.Contains("CREATE TABLE IF NOT EXISTS user_preferences", migration);
        var pgMigration = File.ReadAllText(Path.Combine(
            root, "dba", "mig", "postgresql", "sys.sql"));
        Assert.Contains("218_user_preferences.sql", pgMigration);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Repository root not found.");
    }
}
