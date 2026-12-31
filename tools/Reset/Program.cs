// ResetHarness — settings reset + self-check proof
// (RESET_SETTINGS_STUDY). Proves against temporary stores and a
// real migrated SQLite database:
//   reset: cancel is a no-op; a failed reset rolls back; confirm
//     deletes only the current user's stores, leaves other
//     users/companies and company data untouched, audits, and
//     takes the restart path with saves suppressed;
//   self-check: passes clean on a healthy copy and detects a
//     missing app file, a missing log file, a missing database,
//     and a corrupted database;
//   errors: TLS-8504/8505 resolve in all four languages and the
//     new ToolsWin texts exist in all four catalogs.
using System.Text.Json;
using ShouTech.App.Services;
using ShouTech.Application.Services;
using ShouTech.Domain;
using ShouTech.Infrastructure;

var pass = 0;
var fail = 0;
void Check(string name, bool condition, string detail = "")
{
    Console.WriteLine($"{(condition ? "PASS" : "FAIL")} - {name}{(condition || detail.Length == 0 ? "" : " | " + detail)}");
    if (condition) pass++; else fail++;
}

var root = Path.Combine(Path.GetTempPath(), "reset-harness-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);

// ------------------------------------------------------------ reset stores
var prefsDir = Path.Combine(root, "prefs");
Directory.CreateDirectory(prefsDir);
var userPrefs = Path.Combine(root, "userprefs.json");
var winPref = Path.Combine(prefsDir, "001alice.prefs.json");
var winPrefOtherUser = Path.Combine(prefsDir, "001bob.prefs.json");
var winPrefOtherCompany = Path.Combine(prefsDir, "002alice.prefs.json");
var winPrefDefaults = Path.Combine(prefsDir, "001defaults.prefs.json");
var serWin = Path.Combine(root, "serwin.json");
var posSettings = Path.Combine(root, "pos-settings.json");
var companyDb = Path.Combine(root, "company-sentinel.db");
var companiesIndex = Path.Combine(root, "companies-sentinel.json");

void WriteStores()
{
    File.WriteAllText(userPrefs, "{\"Lang\":\"ar\"}");
    File.WriteAllText(winPref, "{\"Values\":{\"a\":\"1\"}}");
    File.WriteAllText(winPrefOtherUser, "{\"Values\":{\"b\":\"2\"}}");
    File.WriteAllText(winPrefOtherCompany, "{\"Values\":{\"c\":\"3\"}}");
    File.WriteAllText(winPrefDefaults, "{\"Values\":{\"d\":\"4\"}}");
    File.WriteAllText(serWin, "{\"Width\":760}");
    File.WriteAllText(posSettings, "{\"PrinterName\":\"P1\"}");
    File.WriteAllText(companyDb, "company-data-sentinel");
    File.WriteAllText(companiesIndex, "{\"Companies\":[{\"Code\":\"001\"}]}");
}
WriteStores();
var companyDbBefore = File.ReadAllText(companyDb);
var companiesBefore = File.ReadAllText(companiesIndex);

PrefReset.Request MakeRequest() => new(
    "001",
    "alice",
    new PrefReset.Paths(userPrefs, winPref, serWin, posSettings));

var auditCount = 0;
var restartCount = 0;
var cacheClears = 0;
Task Audit()
{
    auditCount++;
    return Task.CompletedTask;
}
void Restart() => restartCount++;

// Cancel: nothing changes.
var cancelled = await PrefReset.ResetAsync(
    MakeRequest(),
    () => Task.FromResult(false),
    Audit,
    Restart,
    () => cacheClears++);
Check("reset: cancel outcome", cancelled.Outcome == PrefReset.Outcome.Cancelled);
Check("reset: cancel deletes nothing",
    File.Exists(userPrefs) && File.Exists(winPref) && File.Exists(serWin) && File.Exists(posSettings));
Check("reset: cancel audits and restarts nothing", auditCount == 0 && restartCount == 0);
Check("reset: cancel leaves saves enabled", !PrefReset.SavesSuppressed);

// Failure: a directory where a store file belongs rolls back.
File.Delete(serWin);
Directory.CreateDirectory(serWin);
var failed = await PrefReset.ResetAsync(
    MakeRequest(),
    () => Task.FromResult(true),
    Audit,
    Restart,
    () => cacheClears++);
Check("reset: blocked store fails the reset", failed.Outcome == PrefReset.Outcome.ResetFailed);
Check("reset: failure rolls stores back",
    File.Exists(userPrefs) && File.Exists(winPref) && File.Exists(posSettings));
Check("reset: failure audits and restarts nothing", auditCount == 0 && restartCount == 0);
Check("reset: failure resumes saves", !PrefReset.SavesSuppressed);
Directory.Delete(serWin);
File.WriteAllText(serWin, "{\"Width\":760}");

// Confirm: only the current user's stores go.
var confirmed = await PrefReset.ResetAsync(
    MakeRequest(),
    () => Task.FromResult(true),
    async () =>
    {
        Check("reset: audit runs after stores are deleted",
            !File.Exists(userPrefs) && !File.Exists(winPref) && !File.Exists(serWin) && !File.Exists(posSettings));
        await Audit();
    },
    () =>
    {
        Check("reset: restart runs with saves suppressed", PrefReset.SavesSuppressed);
        Restart();
    },
    () => cacheClears++);
Check("reset: confirm outcome", confirmed.Outcome == PrefReset.Outcome.RestartStarted);
Check("reset: current user stores deleted",
    !File.Exists(userPrefs) && !File.Exists(winPref) && !File.Exists(serWin) && !File.Exists(posSettings));
Check("reset: deleted paths are exactly the four stores", confirmed.DeletedPaths.Count == 4,
    string.Join(",", confirmed.DeletedPaths));
Check("reset: other user and company stores untouched",
    File.Exists(winPrefOtherUser) && File.Exists(winPrefOtherCompany) && File.Exists(winPrefDefaults));
Check("reset: company data untouched",
    File.ReadAllText(companyDb) == companyDbBefore && File.ReadAllText(companiesIndex) == companiesBefore);
Check("reset: audit and restart taken once", auditCount == 1 && restartCount == 1);
Check("reset: window cache cleared", cacheClears > 0);

// Restart failure: stores stay deleted, saves stay suppressed.
PrefReset.ResumeSavesAfterFailedReset();
WriteStores();
var restartFailed = await PrefReset.ResetAsync(
    MakeRequest(),
    () => Task.FromResult(true),
    Audit,
    () => throw new InvalidOperationException("restart blocked"));
Check("reset: restart failure outcome", restartFailed.Outcome == PrefReset.Outcome.RestartFailed);
Check("reset: restart failure keeps stores deleted", !File.Exists(userPrefs) && !File.Exists(winPref));
Check("reset: restart failure keeps saves suppressed", PrefReset.SavesSuppressed);
PrefReset.ResumeSavesAfterFailedReset();

// ------------------------------------------------------------ self-check
var appDir = Path.Combine(root, "app");
Directory.CreateDirectory(Path.Combine(appDir, "cfg"));
Directory.CreateDirectory(Path.Combine(appDir, "Resources", "Lang"));
Directory.CreateDirectory(Path.Combine(appDir, "Resources", "Errors"));
Directory.CreateDirectory(Path.Combine(appDir, "dba", "mig", "sqlite"));
Directory.CreateDirectory(Path.Combine(appDir, "dba", "mig", "postgresql"));
File.Copy(typeof(PrefReset).Assembly.Location, Path.Combine(appDir, "ShouTech.ERP.dll"));
File.Copy(typeof(ErrorCodes).Assembly.Location, Path.Combine(appDir, "Domain.dll"));
File.Copy(typeof(OperationsService).Assembly.Location, Path.Combine(appDir, "App.dll"));
File.Copy(typeof(OperationsRepository).Assembly.Location, Path.Combine(appDir, "Infra.dll"));
File.WriteAllText(Path.Combine(appDir, "ShouTech.ERP.runtimeconfig.json"), "{}");
File.WriteAllText(Path.Combine(appDir, "ShouTech.ERP.deps.json"), "{}");
File.WriteAllText(Path.Combine(appDir, "cfg", "appset.json"), "{}");
File.WriteAllText(Path.Combine(appDir, "Resources", "Lang", "En.json"), "{}");
File.WriteAllText(Path.Combine(appDir, "Resources", "Errors", "En.json"), "{}");
File.WriteAllText(Path.Combine(appDir, "dba", "mig", "sqlite", "sys.sql"), "-- ok");
File.WriteAllText(Path.Combine(appDir, "dba", "mig", "postgresql", "sys.sql"), "-- ok");

var logDir = Path.Combine(appDir, "log");
Directory.CreateDirectory(logDir);
var logPath = Path.Combine(logDir, "log.log");
var errorsLogPath = Path.Combine(logDir, "e.stc");
File.WriteAllText(logPath, "operational log");
File.WriteAllText(errorsLogPath, "error log");

var dbPath = Path.Combine(root, "company.db");
var migration = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
Check("self-check setup: schema migrates", migration.Success, migration.Message);

var indexPath = Path.Combine(root, "companies.json");
File.WriteAllText(indexPath, "{\"Companies\":[{\"Code\":\"001\",\"Enabled\":true}]}");

var requiredFiles = new[]
{
    "ShouTech.ERP.dll", "Domain.dll", "App.dll", "Infra.dll",
    "ShouTech.ERP.runtimeconfig.json", "ShouTech.ERP.deps.json",
    "cfg/appset.json", "Resources/Lang/En.json", "Resources/Errors/En.json",
    "dba/mig/sqlite/sys.sql", "dba/mig/postgresql/sys.sql"
};

SelfChk.Input MakeInput(string databasePath)
{
    var cs = $"Data Source={databasePath};";
    var repo = new OperationsRepository("SQLite", cs);
    var backups = new List<BkpFileInfo>
    {
        new()
        {
            FilePath = Path.Combine(root, "backup.stb"),
            FileName = "backup.stb",
            SizeBytes = 1,
            LastWriteUtc = DateTime.UtcNow.AddHours(-1),
            IsValid = true,
            Status = "Ok"
        }
    };
    return new SelfChk.Input(
        appDir,
        requiredFiles,
        logDir,
        logPath,
        errorsLogPath,
        logDir,
        indexPath,
        "001",
        databasePath,
        () => new DatabaseHealth("SQLite", cs).CheckAsync(),
        () => repo.GetSchemaVersionAsync(),
        () => repo.GetIntegritySummaryAsync(),
        () => repo.GetTrialBalanceIntegrityAsync("001"),
        () => backups,
        () => Task.FromResult((0, 0, 0)),
        DateTimeOffset.UtcNow);
}

bool ItemIs(SelfChk.Report report, string key, SelfChk.Status status, string? messageKey = null) =>
    report.Items.Any(i => i.Key == key && i.Status == status
        && (messageKey is null || i.MessageKey == messageKey));

var healthy = await SelfChk.RunAsync(MakeInput(dbPath));
Check("self-check: healthy copy has no failures", !healthy.HasFailures,
    string.Join("; ", healthy.Items.Where(i => i.Status == SelfChk.Status.Fail).Select(i => i.Key + ":" + i.MessageKey)));
Check("self-check: healthy copy has no warnings", !healthy.HasWarnings,
    string.Join("; ", healthy.Items.Where(i => i.Status == SelfChk.Status.Warn).Select(i => i.Key + ":" + i.MessageKey)));
Check("self-check: app files pass", ItemIs(healthy, "app-files", SelfChk.Status.Pass, "ToolsWin.SelfCheckFilesOk"));
Check("self-check: log files pass", ItemIs(healthy, "log-files", SelfChk.Status.Pass, "ToolsWin.SelfCheckLogsOk"));
Check("self-check: company data passes", ItemIs(healthy, "company-data", SelfChk.Status.Pass));
Check("self-check: integrity passes", ItemIs(healthy, "integrity", SelfChk.Status.Pass));
Check("self-check: operations pass", ItemIs(healthy, "trial-balance", SelfChk.Status.Pass));
Check("self-check: backups pass", ItemIs(healthy, "backups", SelfChk.Status.Pass));

var langFile = Path.Combine(appDir, "Resources", "Lang", "En.json");
File.Delete(langFile);
var missingFile = await SelfChk.RunAsync(MakeInput(dbPath));
Check("self-check: missing app file detected",
    ItemIs(missingFile, "app-files", SelfChk.Status.Fail, "ToolsWin.SelfCheckFileMissing"));
File.WriteAllText(langFile, "{}");

File.Delete(errorsLogPath);
var missingLog = await SelfChk.RunAsync(MakeInput(dbPath));
Check("self-check: missing log file detected",
    ItemIs(missingLog, "log-files", SelfChk.Status.Fail, "ToolsWin.SelfCheckLogMissing"));
File.WriteAllText(errorsLogPath, "error log");

var missingDb = await SelfChk.RunAsync(MakeInput(Path.Combine(root, "missing.db")));
Check("self-check: missing database detected",
    ItemIs(missingDb, "company-data", SelfChk.Status.Fail, "ToolsWin.SelfCheckDatabaseMissing"));

var corruptPath = Path.Combine(root, "corrupt.db");
File.WriteAllBytes(corruptPath, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
var corrupt = await SelfChk.RunAsync(MakeInput(corruptPath));
Check("self-check: corrupted database detected", corrupt.HasFailures
    && corrupt.Items.Any(i => i.Key == "integrity" && i.Status == SelfChk.Status.Fail));

// ------------------------------------------------------------ catalogs
var errorsDir = FindUp(AppContext.BaseDirectory, Path.Combine("app", "Resources", "Errors"))
    ?? FindUp(Directory.GetCurrentDirectory(), Path.Combine("app", "Resources", "Errors"));
foreach (var lang in new[] { "en", "ar", "fr", "tr" })
{
    var catalog = new ErrorCatalogSvc(() => lang, errorsDir);
    foreach (var (code, name) in new[]
             {
                 (ErrorCodes.SettingsResetFailed, "SettingsResetFailed"),
                 (ErrorCodes.SettingsResetRestartFailed, "SettingsResetRestartFailed")
             })
    {
        var info = catalog.Resolve(code);
        Check($"errors: {code} resolves in {lang}",
            info.Code == code && info.Name == name && !string.IsNullOrWhiteSpace(info.Message),
            $"{info.Code}/{info.Name}");
    }
}

var langDir = FindUp(AppContext.BaseDirectory, Path.Combine("app", "Resources", "Lang"))
    ?? FindUp(Directory.GetCurrentDirectory(), Path.Combine("app", "Resources", "Lang"));
var requiredKeys = new[]
{
    "CardSelfCheck", "CardResetSettings", "ResetSettingsWarning",
    "HealthAppFiles", "HealthLogFiles", "HealthCompanyData",
    "SelfCheckTitle", "SelfCheckFilesOk", "SelfCheckFileMissing",
    "SelfCheckLogsOk", "SelfCheckLogMissing", "SelfCheckCompanyMissing",
    "SelfCheckIntegrityFailed", "SelfCheckBackupsStale"
};
foreach (var file in new[] { "En.json", "Ar.json", "Fr.json", "Tr.json" })
{
    var path = langDir is null ? string.Empty : Path.Combine(langDir, file);
    var present = false;
    if (File.Exists(path))
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        present = document.RootElement.TryGetProperty("ToolsWin", out var tools)
            && requiredKeys.All(k => tools.TryGetProperty(k, out var value)
                && value.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(value.GetString()));
    }
    Check($"texts: ToolsWin reset/self-check keys exist in {file}", present, path);
}

try { Directory.Delete(root, recursive: true); }
catch (Exception ex) { Console.WriteLine($"cleanup note: {ex.GetType().Name}"); }

Console.WriteLine($"RESET HARNESS: {pass} PASS / {fail} FAIL");
return fail == 0 ? 0 : 1;

static string? FindUp(string start, string relative)
{
    var dir = new DirectoryInfo(start);
    for (var i = 0; i < 10 && dir is not null; i++, dir = dir.Parent)
    {
        var candidate = Path.Combine(dir.FullName, relative);
        if (Directory.Exists(candidate))
            return candidate;
    }
    return null;
}
