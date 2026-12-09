using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.App.Services;
using ShouTech.Domain;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>Sale-readiness phase: schedule recurrence, theme
/// resolution, and migration manifest/unknown/lock safety.</summary>
public sealed class SalePhaseTests
{
    [Fact]
    public void NextRun_DailyWeeklyMonthly()
    {
        var after = new DateTime(2026, 12, 9, 9, 0, 0); // Wednesday
        Assert.Equal(new DateTime(2026, 12, 10, 8, 0, 0),
            RptSch.NextRun("DAILY", 1, 0, 1, new TimeSpan(8, 0, 0), after));
        // Monday only (bit 1): next Monday 2026-12-14.
        Assert.Equal(new DateTime(2026, 12, 14, 8, 0, 0),
            RptSch.NextRun("WEEKLY", 1, 1 << 1, 1, new TimeSpan(8, 0, 0), after));
        // Day 31 clamps to February's last day.
        Assert.Equal(new DateTime(2027, 2, 28, 8, 0, 0),
            RptSch.NextRun("MONTHLY", 1, 0, 31, new TimeSpan(8, 0, 0),
                new DateTime(2027, 1, 31, 9, 0, 0)));
    }

    [Fact]
    public void PeriodRange_AndRecipientValidation()
    {
        var today = new DateTime(2026, 12, 9);
        Assert.Equal((new DateTime(2026, 12, 1), today),
            RptSch.PeriodRange("MTD", today));
        Assert.Equal((new DateTime(2026, 11, 1), new DateTime(2026, 11, 30)),
            RptSch.PeriodRange("LASTMONTH", today));
        Assert.True(RptSch.IsValidRecipient("a@example.com"));
        Assert.False(RptSch.IsValidRecipient("not-an-address"));
        Assert.False(RptSch.IsValidRecipient(""));
    }

    [Theory]
    [InlineData("Dark", false, false, "Dark")]
    [InlineData("System", false, true, "Dark")]
    [InlineData("System", false, false, "Light")]
    [InlineData("Light", true, false, "HighContrast")]
    [InlineData("nonsense", false, true, "Light")]
    public void ResolveTheme_WindowsHighContrastWins(
        string preference, bool systemHighContrast, bool systemDark, string expected)
        => Assert.Equal(expected,
            VisuId.ResolveTheme(preference, systemHighContrast, systemDark));

    [Fact]
    public void UnknownAppliedIds_ReportsForeignAndEmpty()
    {
        var migrations = MigrationBundleReader.Load(
            SchemaMigrator.ResolveMigrationDirectory("sqlite"));
        var unknown = MigrationBundleReader.UnknownAppliedIds(
            migrations, new[] { migrations[0].Id, "999_future.sql", "" });
        Assert.Equal(new[] { "999_future.sql", "<empty>" }, unknown);
    }

    [Fact]
    public void ValidateManifest_ShippedBundleMatches()
    {
        foreach (var provider in new[] { "sqlite", "postgresql" })
        {
            var directory = SchemaMigrator.ResolveMigrationDirectory(provider);
            var migrations = MigrationBundleReader.Load(directory);
            MigrationBundleReader.ValidateManifest(directory, provider, migrations);
            Assert.Contains(migrations, m => m.Id.StartsWith("158_", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task MigrationLock_SecondAcquireFailsFast()
    {
        var directory = Path.Combine(Path.GetTempPath(),
            $"shoutech-migration-lock-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var databasePath = Path.Combine(directory, "company.db");
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Pooling = false
        }.ToString();
        try
        {
            await using var first = new SqliteConnection(connectionString);
            await first.OpenAsync();
            await using var held = await MigrationLock.AcquireAsync(
                "sqlite", connectionString, first);
            await using var second = new SqliteConnection(connectionString);
            await second.OpenAsync();
            await Assert.ThrowsAsync<AppError>(() =>
                MigrationLock.AcquireAsync("sqlite", connectionString, second));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }
}
