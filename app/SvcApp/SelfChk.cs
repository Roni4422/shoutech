using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShouTech.App.Configuration;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;

namespace ShouTech.App.Services;

/// <summary>
/// Read-only application self-check (RESET_SETTINGS_STUDY): the
/// app confirms its own components are present and undamaged,
/// the log files exist and are writable in the app log folder,
/// the company data exists and passes the database integrity
/// checks, backups are present and fresh, and posted operations
/// reconcile at the level the existing integrity audits support.
/// The check only reports; it never repairs business data.
/// </summary>
public static class SelfChk
{
    private static readonly string[] LogFolderArg = { "log" };
    private static readonly string[] LooseResourceFiles =
    {
        "cfg/appset.json", "Resources/Lang/En.json", "Resources/Lang/Ar.json",
        "Resources/Lang/Fr.json", "Resources/Lang/Tr.json",
        "Resources/Errors/En.json", "Resources/Errors/Ar.json",
        "Resources/Errors/Fr.json", "Resources/Errors/Tr.json",
        "dba/mig/sqlite/sys.sql", "dba/mig/postgresql/sys.sql"
    };
    private static readonly char[] IntegritySeparators = { ';', ' ', '\t', '\r', '\n' };

    public enum Status
    {
        Pass,
        Warn,
        Fail,
        Info
    }

    public sealed record Item(
        string Key,
        string LabelKey,
        Status Status,
        string MessageKey,
        string[] Args);

    public sealed record Report(IReadOnlyList<Item> Items, DateTimeOffset CheckedAtUtc)
    {
        public bool HasFailures => Items.Any(i => i.Status == Status.Fail);
        public bool HasWarnings => Items.Any(i => i.Status == Status.Warn);
    }

    /// <summary>Everything the check reads. Delegates keep the
    /// core testable against a temporary copy; production wires
    /// the real stores in <see cref="RunCurrentAsync"/>.</summary>
    public sealed record Input(
        string AppDirectory,
        IReadOnlyList<string> RequiredAppFiles,
        string? LogDirectory,
        string? LogFilePath,
        string? ErrorsLogFilePath,
        string? ExpectedLogDirectory,
        string? CompaniesIndexPath,
        string? CompanyCode,
        string? DatabasePath,
        Func<Task<DatabaseHealthResult>>? ConnectionAsync,
        Func<Task<SchemaVersionInfo>>? SchemaAsync,
        Func<Task<string>>? IntegrityAsync,
        Func<Task<TrialBalanceIntegrityResult>>? TrialBalanceAsync,
        Func<IReadOnlyList<BkpFileInfo>>? ListBackups,
        Func<Task<(int Queued, int Failed, int Sent)>>? OutboxAsync,
        DateTimeOffset NowUtc);

    /// <summary>Runs the self-check against the live app: the
    /// running installation, the app log folder, and the current
    /// company's database and backups.</summary>
    public static async Task<Report> RunCurrentAsync(CancellationToken cancellationToken = default)
    {
        var company = AppState.CurrentCompanyCode ?? string.Empty;
        var hasCompany = !string.IsNullOrWhiteSpace(company);
        var ops = AppHost.Operations;
        var logging = AppHost.Logging;

        var input = new Input(
            AppContext.BaseDirectory,
            RequiredAppFiles(),
            logging.LogDirectory,
            logging.LogFilePath,
            logging.ErrorsLogFilePath,
            Path.Combine(LogServ.ResolveAppFolder(AppContext.BaseDirectory), LogServ.LogDirectoryName),
            AppPaths.CompaniesIndex,
            company,
            SqliteDatabasePath(),
            AppHost.DatabaseHealth is null
                ? null
                : () => AppHost.DatabaseHealth.CheckAsync(cancellationToken),
            ops is null || !hasCompany ? null : () => ops.GetSchemaVersionAsync(cancellationToken),
            ops is null || !hasCompany ? null : () => ops.GetIntegritySummaryAsync(cancellationToken),
            ops is null || !hasCompany ? null : () => ops.GetTrialBalanceIntegrityAsync(company, cancellationToken),
            !hasCompany ? null : () => AppHost.Backup.ListBackups(company),
            ops is null || !hasCompany
                ? null
                : async () =>
                {
                    var messages = await ops.GetOutboundMessagesAsync(company, cancellationToken);
                    return (
                        messages.Count(m => string.Equals(m.Status, "QUEUED", StringComparison.OrdinalIgnoreCase)),
                        messages.Count(m => string.Equals(m.Status, "FAILED", StringComparison.OrdinalIgnoreCase)),
                        messages.Count(m => string.Equals(m.Status, "SENT", StringComparison.OrdinalIgnoreCase)));
                },
            DateTimeOffset.UtcNow);

        return await RunAsync(input);
    }

    public static async Task<Report> RunAsync(Input input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var items = new List<Item>();
        CheckAppFiles(input, items);
        CheckLogFiles(input, items);
        CheckCompanyData(input, items);
        await CheckConnectionAsync(input, items);
        await CheckSchemaAsync(input, items);
        await CheckIntegrityAsync(input, items);
        await CheckTrialBalanceAsync(input, items);
        CheckBackups(input, items);
        await CheckOutboxAsync(input, items);
        return new Report(items, input.NowUtc);
    }

    // ------------------------------------------------------------ app files

    /// <summary>The components a working installation must carry:
    /// the executable assemblies, the machine configuration, the
    /// four language and error catalogs, and the migration
    /// bundles both providers start from.</summary>
    private static List<string> RequiredAppFiles()
    {
        var name = Assembly.GetExecutingAssembly().GetName().Name ?? "ShouTech.ERP";
        var files = new List<string>
        {
            name + ".dll",
            "Domain.dll",
            "App.dll",
            "Infra.dll",
            name + ".runtimeconfig.json",
            name + ".deps.json"
        };

        // Customer installations carry these resources encrypted in
        // the pack; the pack itself is the required file and its
        // entries are authenticated by AppFileIsReadable.
        if (ProtPack.IsPresent)
        {
            files.Add(ProtPack.PackFileName);
        }
        else
        {
            files.AddRange(LooseResourceFiles);
        }

        var exe = Path.GetFileName(Environment.ProcessPath);
        if (!string.IsNullOrWhiteSpace(exe)
            && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(exe, "dotnet.exe", StringComparison.OrdinalIgnoreCase))
            files.Insert(0, exe);

        return files;
    }

    private static void CheckAppFiles(Input input, List<Item> items)
    {
        var failures = 0;
        foreach (var relative in input.RequiredAppFiles)
        {
            var path = Path.Combine(input.AppDirectory, relative);
            if (Directory.Exists(path))
            {
                failures++;
                items.Add(new Item("app-files", "ToolsWin.HealthAppFiles", Status.Fail,
                    "ToolsWin.SelfCheckFileDamaged", new[] { relative }));
                continue;
            }
            if (!File.Exists(path))
            {
                failures++;
                items.Add(new Item("app-files", "ToolsWin.HealthAppFiles", Status.Fail,
                    "ToolsWin.SelfCheckFileMissing", new[] { relative }));
                continue;
            }
            if (!AppFileIsReadable(path))
            {
                failures++;
                items.Add(new Item("app-files", "ToolsWin.HealthAppFiles", Status.Fail,
                    "ToolsWin.SelfCheckFileDamaged", new[] { relative }));
            }
        }

        if (failures == 0)
            items.Add(new Item("app-files", "ToolsWin.HealthAppFiles", Status.Pass,
                "ToolsWin.SelfCheckFilesOk",
                new[] { input.RequiredAppFiles.Count.ToString(CultureInfo.InvariantCulture) }));
    }

    /// <summary>Presence alone is not "undamaged": JSON components
    /// must parse, assemblies must carry readable metadata, and
    /// every file must be non-empty and readable. Without a
    /// signed installer manifest this proves readability, not
    /// cryptographic authenticity (recorded in the study).</summary>
    private static bool AppFileIsReadable(string path)
    {
        try
        {
            if (new FileInfo(path).Length == 0)
                return false;

            var extension = Path.GetExtension(path);
            if (string.Equals(Path.GetFileName(path), ProtPack.PackFileName, StringComparison.OrdinalIgnoreCase))
            {
                // Every required resource must be present and
                // authenticate (AES-GCM) inside the pack.
                foreach (var required in new[]
                         {
                             "cfg/appset.json", "Resources/Lang/En.json",
                             "Resources/Errors/En.json", "dba/mig/checksums.json",
                             "dba/mig/sqlite/sys.sql", "dba/mig/postgresql/sys.sql"
                         })
                {
                    if (!ProtPack.TryRead(required, out var bytes) || bytes.Length == 0)
                        return false;
                }
                return true;
            }
            if (string.Equals(extension, ".json", StringComparison.OrdinalIgnoreCase))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(path));
                return true;
            }
            if (string.Equals(extension, ".dll", StringComparison.OrdinalIgnoreCase))
            {
                _ = AssemblyName.GetAssemblyName(path);
                return true;
            }

            using var stream = File.OpenRead(path);
            return stream.ReadByte() >= 0;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.ToolsHealthCheckFailed, ex, "SelfChk.AppFiles");
            return false;
        }
    }

    // ------------------------------------------------------------ log files

    private static void CheckLogFiles(Input input, List<Item> items)
    {
        var failures = 0;
        if (string.IsNullOrWhiteSpace(input.LogDirectory) || !Directory.Exists(input.LogDirectory))
        {
            items.Add(new Item("log-files", "ToolsWin.HealthLogFiles", Status.Fail,
                "ToolsWin.SelfCheckLogMissing", LogFolderArg));
            return;
        }

        failures += CheckLogFile(input.LogDirectory, input.LogFilePath, "log.log", items);
        failures += CheckLogFile(input.LogDirectory, input.ErrorsLogFilePath, "errors.log", items);
        if (failures > 0)
            return;

        if (!string.IsNullOrWhiteSpace(input.ExpectedLogDirectory)
            && !PathsEqual(input.LogDirectory, input.ExpectedLogDirectory))
        {
            items.Add(new Item("log-files", "ToolsWin.HealthLogFiles", Status.Warn,
                "ToolsWin.SelfCheckLogFallback", Array.Empty<string>()));
            return;
        }

        items.Add(new Item("log-files", "ToolsWin.HealthLogFiles", Status.Pass,
            "ToolsWin.SelfCheckLogsOk", Array.Empty<string>()));
    }

    private static int CheckLogFile(string logDirectory, string? path, string expectedName, List<Item> items)
    {
        if (string.IsNullOrWhiteSpace(path)
            || !string.Equals(Path.GetFileName(path), expectedName, StringComparison.OrdinalIgnoreCase)
            || !PathsEqual(Path.GetDirectoryName(path) ?? string.Empty, logDirectory)
            || !File.Exists(path))
        {
            items.Add(new Item("log-files", "ToolsWin.HealthLogFiles", Status.Fail,
                "ToolsWin.SelfCheckLogMissing", new[] { expectedName }));
            return 1;
        }

        try
        {
            // Opened read/write and closed without writing: this
            // proves the log is writable without changing it.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            return 0;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.ToolsHealthCheckFailed, ex, "SelfChk.LogFiles");
            items.Add(new Item("log-files", "ToolsWin.HealthLogFiles", Status.Fail,
                "ToolsWin.SelfCheckLogNotWritable", new[] { expectedName }));
            return 1;
        }
    }

    private static bool PathsEqual(string left, string right)
    {
        static string Normalize(string value) =>
            Path.GetFullPath(value).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(Normalize(left), Normalize(right), StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------ company data

    private static void CheckCompanyData(Input input, List<Item> items)
    {
        if (string.IsNullOrWhiteSpace(input.CompanyCode)
            || string.IsNullOrWhiteSpace(input.CompaniesIndexPath)
            || !File.Exists(input.CompaniesIndexPath))
        {
            items.Add(new Item("company-data", "ToolsWin.HealthCompanyData", Status.Fail,
                "ToolsWin.SelfCheckCompanyMissing", Array.Empty<string>()));
            return;
        }

        bool found;
        try
        {
            found = CompanyIndexContains(input.CompaniesIndexPath, input.CompanyCode);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.ToolsHealthCheckFailed, ex, "SelfChk.CompanyData");
            items.Add(new Item("company-data", "ToolsWin.HealthCompanyData", Status.Fail,
                "ToolsWin.SelfCheckCompanyIndexDamaged", Array.Empty<string>()));
            return;
        }

        if (!found)
        {
            items.Add(new Item("company-data", "ToolsWin.HealthCompanyData", Status.Fail,
                "ToolsWin.SelfCheckCompanyMissing", Array.Empty<string>()));
            return;
        }

        if (input.DatabasePath is not null
            && (!File.Exists(input.DatabasePath) || new FileInfo(input.DatabasePath).Length == 0))
        {
            items.Add(new Item("company-data", "ToolsWin.HealthCompanyData", Status.Fail,
                "ToolsWin.SelfCheckDatabaseMissing", Array.Empty<string>()));
            return;
        }

        items.Add(new Item("company-data", "ToolsWin.HealthCompanyData", Status.Pass,
            "ToolsWin.SelfCheckCompanyOk", Array.Empty<string>()));
    }

    /// <summary>Reads only the company code and enabled flag from
    /// the index; stored credentials in the same file are never
    /// read into the report.</summary>
    private static bool CompanyIndexContains(string indexPath, string companyCode)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(indexPath));
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("Companies", out var companies)
            || companies.ValueKind != JsonValueKind.Array)
            return false;

        foreach (var company in companies.EnumerateArray())
        {
            if (company.ValueKind != JsonValueKind.Object
                || !company.TryGetProperty("Code", out var code)
                || code.ValueKind != JsonValueKind.String
                || !string.Equals(code.GetString(), companyCode, StringComparison.OrdinalIgnoreCase))
                continue;
            if (company.TryGetProperty("Enabled", out var enabled)
                && enabled.ValueKind == JsonValueKind.False)
                continue;
            return true;
        }
        return false;
    }

    private static string? SqliteDatabasePath()
    {
        if (DatabaseRuntime.IsPostgreSql())
            return null;
        var connection = DatabaseRuntime.GetConnectionString() ?? string.Empty;
        foreach (var part in connection.Split(';'))
        {
            var pair = part.Split('=', 2);
            if (pair.Length == 2
                && pair[0].Trim().Equals("Data Source", StringComparison.OrdinalIgnoreCase))
                return pair[1].Trim();
        }
        return null;
    }

    // ------------------------------------------------------------ database checks

    private static async Task CheckConnectionAsync(Input input, List<Item> items)
    {
        if (input.ConnectionAsync is null)
        {
            items.Add(NotChecked("connection", "ToolsWin.HealthConnection"));
            return;
        }
        try
        {
            var result = await input.ConnectionAsync();
            items.Add(result.IsAvailable
                ? new Item("connection", "ToolsWin.HealthConnection", Status.Pass,
                    "ToolsWin.SelfCheckConnectionOk", Array.Empty<string>())
                : new Item("connection", "ToolsWin.HealthConnection", Status.Fail,
                    "ToolsWin.SelfCheckConnectionFailed", Array.Empty<string>()));
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.ToolsHealthCheckFailed, ex, "SelfChk.Connection");
            items.Add(new Item("connection", "ToolsWin.HealthConnection", Status.Fail,
                "ToolsWin.SelfCheckConnectionFailed", Array.Empty<string>()));
        }
    }

    private static async Task CheckSchemaAsync(Input input, List<Item> items)
    {
        if (input.SchemaAsync is null)
        {
            items.Add(NotChecked("schema", "ToolsWin.HealthSchema"));
            return;
        }
        try
        {
            var schema = await input.SchemaAsync();
            items.Add(schema.AppliedCount == 0
                ? new Item("schema", "ToolsWin.HealthSchema", Status.Fail,
                    "ToolsWin.SchemaNone", Array.Empty<string>())
                : new Item("schema", "ToolsWin.HealthSchema", Status.Pass,
                    "ToolsWin.SchemaValue",
                    new[]
                    {
                        schema.AppliedCount.ToString(CultureInfo.InvariantCulture),
                        schema.HighestMigrationId
                    }));
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.ToolsHealthCheckFailed, ex, "SelfChk.Schema");
            items.Add(new Item("schema", "ToolsWin.HealthSchema", Status.Fail,
                "ToolsWin.SelfCheckCheckFailed", Array.Empty<string>()));
        }
    }

    private static async Task CheckIntegrityAsync(Input input, List<Item> items)
    {
        if (input.IntegrityAsync is null)
        {
            items.Add(NotChecked("integrity", "ToolsWin.HealthIntegrity"));
            return;
        }
        try
        {
            var summary = await input.IntegrityAsync();
            items.Add(IntegritySummaryIsClean(summary)
                ? new Item("integrity", "ToolsWin.HealthIntegrity", Status.Pass,
                    "ToolsWin.SelfCheckIntegrityOk", Array.Empty<string>())
                : new Item("integrity", "ToolsWin.HealthIntegrity", Status.Fail,
                    "ToolsWin.SelfCheckIntegrityFailed", new[] { summary }));
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.ToolsHealthCheckFailed, ex, "SelfChk.Integrity");
            items.Add(new Item("integrity", "ToolsWin.HealthIntegrity", Status.Fail,
                "ToolsWin.SelfCheckCheckFailed", Array.Empty<string>()));
        }
    }

    /// <summary>Same verdict rule as the Maintenance window: the
    /// provider summary must say integrity_check ok and every
    /// violation counter it reports must be zero.</summary>
    private static bool IntegritySummaryIsClean(string summary)
    {
        if (string.IsNullOrWhiteSpace(summary))
            return false;
        if (summary.Contains("integrity_check:", StringComparison.OrdinalIgnoreCase)
            && !summary.Contains("integrity_check: ok", StringComparison.OrdinalIgnoreCase))
            return false;

        foreach (var metric in new[] { "foreign_key_violations", "invalid_indexes", "unvalidated_constraints" })
        {
            var marker = metric + ":";
            var index = summary.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
                continue;
            var value = summary[(index + marker.Length)..].TrimStart();
            var token = value.Split(IntegritySeparators, StringSplitOptions.RemoveEmptyEntries)[0];
            if (!long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) || count != 0)
                return false;
        }
        return true;
    }

    private static async Task CheckTrialBalanceAsync(Input input, List<Item> items)
    {
        if (input.TrialBalanceAsync is null)
        {
            items.Add(NotChecked("trial-balance", "ToolsWin.HealthTrialBalance"));
            return;
        }
        try
        {
            var audit = await input.TrialBalanceAsync();
            var issues = audit.UnbalancedEntries.Count + audit.OrphanLineCount + audit.PostedEntriesWithoutLines;
            items.Add(audit.IsClean
                ? new Item("trial-balance", "ToolsWin.HealthTrialBalance", Status.Pass,
                    "ToolsWin.TbClean", Array.Empty<string>())
                : new Item("trial-balance", "ToolsWin.HealthTrialBalance", Status.Fail,
                    "ToolsWin.TbIssues", new[] { issues.ToString(CultureInfo.InvariantCulture) }));
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.ToolsHealthCheckFailed, ex, "SelfChk.TrialBalance");
            items.Add(new Item("trial-balance", "ToolsWin.HealthTrialBalance", Status.Fail,
                "ToolsWin.SelfCheckCheckFailed", Array.Empty<string>()));
        }
    }

    // ------------------------------------------------------------ backups & operations

    private static void CheckBackups(Input input, List<Item> items)
    {
        if (input.ListBackups is null)
        {
            items.Add(NotChecked("backups", "ToolsWin.HealthBackups"));
            return;
        }
        try
        {
            var files = input.ListBackups();
            if (files.Count == 0)
            {
                items.Add(new Item("backups", "ToolsWin.HealthBackups", Status.Warn,
                    "ToolsWin.BackupNever", Array.Empty<string>()));
                return;
            }

            var newest = files.Max(f => f.LastWriteUtc);
            var days = (int)Math.Floor((input.NowUtc.UtcDateTime - newest).TotalDays);
            var args = new[]
            {
                files.Count.ToString(CultureInfo.InvariantCulture),
                newest.ToLocalTime().ToString("g", CultureInfo.CurrentCulture),
                days.ToString(CultureInfo.InvariantCulture)
            };
            items.Add(days > 7
                ? new Item("backups", "ToolsWin.HealthBackups", Status.Warn,
                    "ToolsWin.SelfCheckBackupsStale", args)
                : new Item("backups", "ToolsWin.HealthBackups", Status.Pass,
                    "ToolsWin.BackupValue", args));
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.ToolsHealthCheckFailed, ex, "SelfChk.Backups");
            items.Add(new Item("backups", "ToolsWin.HealthBackups", Status.Fail,
                "ToolsWin.SelfCheckCheckFailed", Array.Empty<string>()));
        }
    }

    private static async Task CheckOutboxAsync(Input input, List<Item> items)
    {
        if (input.OutboxAsync is null)
        {
            items.Add(NotChecked("outbox", "ToolsWin.HealthOutbox"));
            return;
        }
        try
        {
            var (queued, failed, sent) = await input.OutboxAsync();
            items.Add(new Item("outbox", "ToolsWin.HealthOutbox",
                failed > 0 ? Status.Warn : Status.Pass,
                "ToolsWin.OutboxValue",
                new[]
                {
                    queued.ToString(CultureInfo.InvariantCulture),
                    failed.ToString(CultureInfo.InvariantCulture),
                    sent.ToString(CultureInfo.InvariantCulture)
                }));
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.ToolsHealthCheckFailed, ex, "SelfChk.Outbox");
            items.Add(new Item("outbox", "ToolsWin.HealthOutbox", Status.Fail,
                "ToolsWin.SelfCheckCheckFailed", Array.Empty<string>()));
        }
    }

    private static Item NotChecked(string key, string labelKey) =>
        new(key, labelKey, Status.Warn, "ToolsWin.SelfCheckNotChecked", Array.Empty<string>());
}
