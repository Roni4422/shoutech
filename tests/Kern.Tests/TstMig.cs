using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Shared migrated-template fixture (CI timeout fix, 2026-12-16).
///
/// Every database test used to apply the full migration bundle to a
/// fresh SQLite file — hundreds of migrations, each in its own
/// transaction, plus (for the chain tests) a spawned SqlMigrator
/// process. At roughly 8 s per test that alone pushed the serial
/// Windows suite past its 60-minute job timeout.
///
/// A fresh database is a pure function of the shipped bundle, so it
/// is built ONCE per test process (once through the in-process
/// SchemaMigrator, once through the external SqlMigrator, preserving
/// each fixture family's original provenance) and file-copied per
/// test. Anything that is NOT a fresh database — an existing file
/// being re-migrated, upgraded, or checked for checksum/idempotency
/// behaviour — always goes through the real migrator unchanged, so
/// migrator coverage (SchMgT, double-run facts) is not weakened.
/// </summary>
internal static class TstMig
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static string? _inProcessTemplate;
    private static int _inProcessApplied;
    private static string? _externalTemplate;

    /// <summary>Drop-in replacement for SchemaMigrator.ApplyAllAsync
    /// in fixtures: fresh SQLite targets are template copies,
    /// everything else delegates to the real migrator.</summary>
    public static async Task<SchemaMigrator.MigrationResult> ApplyAllAsync(
        string provider, string connectionString, CancellationToken cancellationToken = default)
    {
        var target = FreshSqliteTarget(provider, connectionString);
        if (target is null)
            return await SchemaMigrator.ApplyAllAsync(provider, connectionString, cancellationToken);

        var template = await InProcessTemplateAsync(cancellationToken);
        CopyTemplate(template, target);
        return new SchemaMigrator.MigrationResult
        {
            Success = true,
            Provider = "sqlite",
            AppliedCount = _inProcessApplied,
            SkippedCount = 0,
            Message = $"Schema migrations completed for sqlite (template copy). Applied={_inProcessApplied}, Skipped=0."
        };
    }

    /// <summary>Drop-in replacement for the duplicated per-class
    /// external-SqlMigrator helpers: fresh targets are copies of a
    /// template the external migrator built once; existing targets
    /// are re-migrated by the external migrator for real.</summary>
    public static void ApplySqliteMigrations(string databasePath)
    {
        if (File.Exists(databasePath) && new FileInfo(databasePath).Length > 0)
        {
            RunExternalMigrator(databasePath);
            return;
        }
        CopyTemplate(ExternalTemplate(), databasePath);
    }

    private static string? FreshSqliteTarget(string provider, string connectionString)
    {
        if (!string.Equals(provider?.Trim(), "sqlite", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(connectionString))
            return null;
        string dataSource;
        if (connectionString.Contains('='))
        {
            var builder = new SqliteConnectionStringBuilder(connectionString);
            if (builder.Mode is SqliteOpenMode.Memory or SqliteOpenMode.ReadOnly)
                return null;
            dataSource = builder.DataSource;
        }
        else
        {
            dataSource = connectionString.Trim();
        }
        if (string.IsNullOrWhiteSpace(dataSource)
            || string.Equals(dataSource, ":memory:", StringComparison.Ordinal)
            || dataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            return null;
        // Existing non-empty database: upgrade / idempotency /
        // checksum semantics belong to the real migrator.
        if (File.Exists(dataSource) && new FileInfo(dataSource).Length > 0)
            return null;
        return dataSource;
    }

    private static async Task<string> InProcessTemplateAsync(CancellationToken cancellationToken)
    {
        if (_inProcessTemplate is not null)
            return _inProcessTemplate;
        await Gate.WaitAsync(cancellationToken);
        try
        {
            if (_inProcessTemplate is not null)
                return _inProcessTemplate;
            var template = TemplatePath("inprocess");
            var result = await SchemaMigrator.ApplyAllAsync("SQLite", template, cancellationToken);
            Assert.True(result.Success, result.Message);
            _inProcessApplied = result.AppliedCount;
            Checkpoint(template);
            return _inProcessTemplate = template;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static string ExternalTemplate()
    {
        if (_externalTemplate is not null)
            return _externalTemplate;
        Gate.Wait();
        try
        {
            if (_externalTemplate is not null)
                return _externalTemplate;
            var template = TemplatePath("external");
            RunExternalMigrator(template);
            Checkpoint(template);
            return _externalTemplate = template;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static string TemplatePath(string kind)
    {
        var path = Path.Combine(Path.GetTempPath(),
            $"shoutech-template-{kind}-{Environment.ProcessId}.db");
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            if (File.Exists(path + suffix))
                File.Delete(path + suffix);
        return path;
    }

    private static void Checkpoint(string template)
    {
        using (var connection = new SqliteConnection($"Data Source={template};"))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE); PRAGMA journal_mode=DELETE;";
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();
    }

    private static void CopyTemplate(string template, string target)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(target));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        foreach (var suffix in new[] { "-wal", "-shm" })
            if (File.Exists(target + suffix))
                File.Delete(target + suffix);
        File.Copy(template, target, overwrite: true);
    }

    private static void RunExternalMigrator(string databasePath)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "dba", "mig")))
            root = root.Parent;

        Assert.NotNull(root);
        // The tool project lives in tools/SqlMig (built there by
        // CI); the Windows test build also copies it under
        // tools/SqlMigrator. Search both so parity and Windows
        // runs find the same built migrator.
        var migrator = Path.Combine(root!.FullName, "tools",
            "SqlMigrator", "bin", "Release", "net10.0",
            "SqlMigrator.dll");
        foreach (var folder in new[] { "SqlMigrator", "SqlMig" })
        {
            var migratorRoot = Path.Combine(root.FullName, "tools",
                folder, "bin");
            if (!Directory.Exists(migratorRoot))
                continue;
            foreach (var candidate in Directory.EnumerateFiles(migratorRoot, "SqlMigrator.dll", SearchOption.AllDirectories))
            {
                if (!File.Exists(migrator) || File.GetLastWriteTimeUtc(candidate) > File.GetLastWriteTimeUtc(migrator))
                    migrator = candidate;
            }
        }
        Assert.True(File.Exists(migrator), $"SQL migrator was not built: {migrator}");

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                WorkingDirectory = root.FullName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };
        process.StartInfo.ArgumentList.Add(migrator);
        process.StartInfo.ArgumentList.Add("--provider");
        process.StartInfo.ArgumentList.Add("sqlite");
        process.StartInfo.ArgumentList.Add("--connection");
        process.StartInfo.ArgumentList.Add($"Data Source={databasePath};");

        Assert.True(process.Start(), "Could not start the DBA SQL migrator.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(120_000), "DBA SQL migrations timed out.");
        var output = stdout.GetAwaiter().GetResult();
        var errors = stderr.GetAwaiter().GetResult();
        Assert.True(process.ExitCode == 0,
            $"Applying SQLite DBA migrations failed (exit {process.ExitCode}).\n{output}\n{errors}");
    }
}
