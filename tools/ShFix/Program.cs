// ShellFixHarness — 2026-12-02 shell/schema fix proof.
// Proves: a behind-schema company database (missing the tables from
// migrations 133-135, as in Man's log) is upgraded by the exact
// company-open entry point; the failing permission/tax queries then
// succeed; the opaque encrypted error index (n.stc) contains the complete catalog index;
// WhsWin no longer carries the invalid MultiTrigger/Binding template;
// the ribbon census is unchanged.
using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using ShouTech.App.Services;

var pass = 0;
var fail = 0;
void Check(string name, bool condition, string detail = "")
{
    Console.WriteLine($"{(condition ? "PASS" : "FAIL")} - {name}{(condition || detail.Length == 0 ? "" : " | " + detail)}");
    if (condition) pass++; else fail++;
}

var root = Path.Combine(Path.GetTempPath(), "shellfix-harness-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var dbPath = Path.Combine(root, "company001.db");
var cs = new SqliteConnectionStringBuilder
{
    DataSource = dbPath,
    Mode = SqliteOpenMode.ReadWriteCreate,
    ForeignKeys = true,
    Pooling = false
}.ToString();

async Task<bool> TableExists(string table)
{
    await using var connection = new SqliteConnection(cs);
    await connection.OpenAsync();
    await using var command = connection.CreateCommand();
    command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=$name;";
    command.Parameters.AddWithValue("$name", table);
    return (long)(await command.ExecuteScalarAsync() ?? 0L) == 1L;
}

var fresh = await SchemaMigrator.ApplyAllAsync("sqlite", cs);
Check("fresh migrate succeeds", fresh.Success, fresh.Message);
Check("fresh has user_permission_templates", await TableExists("user_permission_templates"));
Check("fresh has tax_programs", await TableExists("tax_programs"));

await using (var connection = new SqliteConnection(cs))
{
    await connection.OpenAsync();
    await using var command = connection.CreateCommand();
    command.CommandText = """
        DROP TABLE user_permission_templates;
        DROP TABLE permission_template_grants;
        DROP TABLE permission_templates;
        DROP TABLE tax_programs;
        DELETE FROM schema_migrations
        WHERE migration_id IN (
            '133_permission_templates.sql',
            '134_multi_tax_programs.sql',
            '135_invoice_tax_program.sql');
        """;
    await command.ExecuteNonQueryAsync();
}
Check("behind-schema: user_permission_templates missing", !await TableExists("user_permission_templates"));
Check("behind-schema: tax_programs missing", !await TableExists("tax_programs"));

var bootstrapper = typeof(LogServ).Assembly.GetType("ShouTech.App.SchemaBootstrapper");
Check("SchemaBootstrapper found", bootstrapper != null);
bootstrapper!.GetMethod("Reset", Type.EmptyTypes)!.Invoke(null, null);
bootstrapper.GetMethod("EnsureSchema", new[] { typeof(string), typeof(string) })!
    .Invoke(null, new object[] { "sqlite", cs });
Check("company-open upgrade restores user_permission_templates", await TableExists("user_permission_templates"));
Check("company-open upgrade restores permission_templates", await TableExists("permission_templates"));
Check("company-open upgrade restores tax_programs", await TableExists("tax_programs"));

await using (var connection = new SqliteConnection(cs))
{
    await connection.OpenAsync();
    await using var command = connection.CreateCommand();
    command.CommandText = "SELECT COUNT(*) FROM user_permission_templates;";
    Check("permission-template query succeeds", (long)(await command.ExecuteScalarAsync() ?? -1L) >= 0L);
    command.CommandText = "SELECT COUNT(*) FROM tax_programs;";
    Check("tax-program query succeeds", (long)(await command.ExecuteScalarAsync() ?? -1L) >= 0L);
}

var log = new LogServ();
var indexPath = Path.Combine(log.LogDirectory, "n.stc");
Check("n.stc exists", File.Exists(indexPath));
Check("no readable error-index.json", !File.Exists(Path.Combine(log.LogDirectory, "error-index.json")));
var indexJson = SecSt.Read(indexPath) ?? "";
Check("n.stc is not empty placeholder", indexJson.Trim() != "{}");
using (var document = JsonDocument.Parse(indexJson))
{
    var hasCatalog = document.RootElement.TryGetProperty("Catalog", out var catalog);
    Check("error-index has Catalog section", hasCatalog);
    if (hasCatalog)
    {
        var codes = catalog.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Check("catalog index non-empty", codes.Count > 0, codes.Count.ToString());
        Check("catalog index has AUTH-2006 PermissionLoadFailed",
            catalog.TryGetProperty("AUTH-2006", out var auth) &&
            auth.GetProperty("Name").GetString() == "PermissionLoadFailed");
        Check("catalog index has DB-1005 DatabaseQueryFailed",
            catalog.TryGetProperty("DB-1005", out var db) &&
            db.GetProperty("Name").GetString() == "DatabaseQueryFailed");
        Check("catalog index carries Arabic text",
            catalog.TryGetProperty("AUTH-2006", out var auth2) &&
            auth2.GetProperty("Messages").TryGetProperty("ar", out _));
        var expected = ErrorCatalogSvc.BuildCatalogIndex().Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        Check("catalog index code-complete", codes.SetEquals(expected), $"{codes.Count} vs {expected.Count}");
    }
}

string? FindSourceRoot()
{
    var directory = new DirectoryInfo(AppContext.BaseDirectory);
    while (directory != null)
    {
        if (File.Exists(Path.Combine(directory.FullName, "app", "Views", "WhsWin.xaml")))
            return directory.FullName;
        directory = directory.Parent;
    }
    return null;
}

var repoRoot = FindSourceRoot();
Check("repo root found", repoRoot != null);
if (repoRoot != null)
{
    var whs = File.ReadAllText(Path.Combine(repoRoot, "app", "Views", "WhsWin.xaml"));
    Check("WhsWin has no MultiTrigger with Binding condition",
        !whs.Contains("<MultiTrigger>") && whs.Contains("<MultiDataTrigger>"));
    var mwin = File.ReadAllText(Path.Combine(repoRoot, "app", "Views", "MWin.xaml"));
    var tabs = mwin.Split("<ribbon:RibbonTab").Length - 1;
    var buttons = mwin.Split("<ribbon:RibbonButton").Length - 1;
    Check("ribbon census 17 tabs", tabs == 17, tabs.ToString());
    Check("ribbon census 275 buttons", buttons == 275, buttons.ToString());
    Check("ribbon visible, no NavPane", !mwin.Contains("NavPane") && !mwin.Contains("RibbonControl\" Visibility=\"Collapsed\""));
    // One visible menu bar: the native ribbon only. The old
    // MainMenu text bar is gone; the quick-access bar below the
    // ribbon stays visible with all 12 routes + accent picker.
    Check("exactly one menu bar (ribbon, no MainMenu)",
        !mwin.Contains("<Menu") && !mwin.Contains("MainMenu") &&
        mwin.Split("<ribbon:Ribbon ").Length - 1 == 1);
    Check("quick bar visible below ribbon",
        mwin.Contains("QuickAccessBar\" Grid.Row=\"2\" Visibility=\"Visible\"") &&
        mwin.Contains("RibbonControl\"") && mwin.IndexOf("RibbonControl", StringComparison.Ordinal) < mwin.IndexOf("QuickAccessBar", StringComparison.Ordinal));
    foreach (var key in new[]
             {
                 "Invoices.SalesInvoice", "POS.OpenCashier", "Orders.SalesOrder",
                 "Inventory.ItemCard", "View.ItemTree",
                 "View.ChartOfAccounts", "Accounts.Ledger", "Accounts.GeneralJournal",
                 "Bonds.JournalVoucher", "Bonds.ReceiptVoucher",
                 "Customers.CustomerCard", "Accounts.CustomerStatement", "Customers.CustomerBalance",
                 "Bonds.ReceiptCheque", "Banks.DefineBanks",
                 "Tools.Backup", "View.InfoWindow", "Help.Suggestions"
             })
        Check($"quick route {key}", mwin.Contains($"Tag=\"{key}\""));
    Check("quick dashboard/reports/bin/accent present",
        mwin.Contains("ShowDashboardCommand") && mwin.Contains("OnQuickReportsClick") &&
        mwin.Contains("QuickRecycleBinButton") && mwin.Contains("AccentPickerButton"));
    // Quick bar is text-only: census every button on the bar. Each
    // route button carries a localized text caption; the only
    // non-text content allowed is the accent picker's color swatch
    // (it shows the color itself, not an icon) and the separators.
    var shRibn = File.ReadAllText(Path.Combine(repoRoot, "app", "Themes", "ShRibn.xaml"));
    var quickStart = mwin.IndexOf("<Border x:Name=\"QuickAccessBar\"", StringComparison.Ordinal);
    var quickEnd = quickStart >= 0 ? mwin.IndexOf("</WrapPanel>", quickStart, StringComparison.Ordinal) : -1;
    var quickBar = quickStart >= 0 && quickEnd > quickStart
        ? mwin.Substring(quickStart, quickEnd - quickStart)
        : string.Empty;
    var quickButtons = quickBar.Split("<Button").Length - 1;
    var quickCaptions = quickBar.Split("Content=\"").Length - 1;
    var quickKeys = quickBar.Split("loc:LocProps.Key=\"").Length - 1;
    Check("quick bar text-only (no glyphs/icons)",
        quickBar.Length > 0 &&
        quickButtons == quickCaptions + 1 && // +1: accent swatch button
        quickKeys == quickCaptions &&
        !quickBar.Contains("<Image") && !quickBar.Contains("<Path") &&
        !quickBar.Contains("<TextBlock") && !quickBar.Contains("QuickBarProps") &&
        !quickBar.Contains("Glyph") && !quickBar.Contains("Icon=") &&
        !shRibn.Contains("QuickBarProps") && !shRibn.Contains("Segoe MDL2") &&
        !shRibn.Contains("<Image") && !shRibn.Contains("<TextBlock") &&
        shRibn.Contains("ContentPresenter") &&
        quickBar.Contains("loc:LocProps.Key=\"Invoices.SalesInvoice\"") &&
        quickBar.Contains("loc:LocProps.Key=\"RecycleBin.Title\""));
    Check("quick bar wraps instead of clipping routes",
        mwin.Contains("<WrapPanel x:Name=\"QuickAccessPanel\"") &&
        shRibn.Contains("MinHeight\" Value=\"38\""));
    // Phenix-photo shell census: localized identity labels,
    // live date/time, database provider, stale-backup alert.
    Check("status identity localized + provider + clock",
        mwin.Contains("loc:LocProps.Key=\"POS.StatusCompany\"") &&
        mwin.Contains("loc:LocProps.Key=\"POS.StatusUser\"") &&
        mwin.Contains("loc:LocProps.Key=\"POS.StatusDatabase\"") &&
        mwin.Contains("CurrentDatabaseProvider") &&
        mwin.Contains("CurrentDate") && mwin.Contains("CurrentTime") &&
        mwin.Contains("BackupAlertStatusItem"));
    var locCode = File.ReadAllText(Path.Combine(repoRoot, "app", "Localization", "Loc.cs"));
    Check("HR ribbon tab localized",
        locCode.Contains("[\"TabHR\"] = (\"Menu.HR\""));
    var mwinCode = File.ReadAllText(Path.Combine(repoRoot, "app", "Views", "MWin.xaml.cs"));
    Check("quick special routes + backup alert wired",
        mwinCode.Contains("\"Inventory.ItemCard\"") &&
        mwinCode.Contains("\"Tools.Backup\"") &&
        mwinCode.Contains("InfoWin.ShowLast(this)") &&
        mwinCode.Contains("RefreshBackupAlert") &&
        mwinCode.Contains("ListBackups(company)"));
    Check("company-switch freeze keeps File Open/Exit",
        mwinCode.Contains("RibbonOpenCompanyButton") && mwinCode.Contains("RibbonExitButton") &&
        !mwinCode.Contains("MainMenu"));
    var prefs = File.ReadAllText(Path.Combine(repoRoot, "app", "UsrPref.cs"));
    Check("quick bar restored by prefs migration",
        prefs.Contains("CurrentPrefsVersion = 2") && prefs.Contains("ShowToolBar = true"));
    // Startup/shell typography exception: window sizes unchanged,
    // 11pt base / 13pt titles via central tokens.
    var logWin = File.ReadAllText(Path.Combine(repoRoot, "app", "Views", "LogWin.xaml"));
    var comWin = File.ReadAllText(Path.Combine(repoRoot, "app", "Views", "ComWin.xaml"));
    Check("LogWin size unchanged, startup type tokens",
        logWin.Contains("Width=\"380\" Height=\"270\"") &&
        logWin.Contains("StartupShellFontSize") && logWin.Contains("StartupShellTitleFontSize") &&
        logWin.Contains("StartupFieldHeight"));
    Check("ComWin size unchanged, startup type tokens",
        comWin.Contains("Width=\"400\"") && comWin.Contains("Height=\"260\"") &&
        comWin.Contains("StartupShellFontSize") && comWin.Contains("StartupShellTitleFontSize") &&
        comWin.Contains("StartupFieldHeight"));
    Check("MWin startup type tokens",
        mwin.Contains("StartupShellFontSize") && mwin.Contains("StartupShellTitleFontSize"));
}

Console.WriteLine($"ShellFixHarness: {pass} passed, {fail} failed");
return fail == 0 ? 0 : 1;
