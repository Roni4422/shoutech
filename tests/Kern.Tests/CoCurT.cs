using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Data.Sqlite;
using ShouTech.App;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Ultimate 2.11 (Man 2026-12-30): the open company's currency is the
/// ONE program-wide default. Pins:
///   * textual guard — no SAR/SYP default/fallback anywhere in
///     app/src outside the declared legitimate list (currency
///     catalog, Saudi ZATCA/tax pack, neighbour-currency lists,
///     amount-in-words catalog, supported-codes list);
///   * blank currency resolves to the company currency, explicit
///     foreign currency wins, missing company currency fails closed;
///   * live switch — opening a KWD company then an AED company (and
///     back) switches CoCcy/ShellContext/NumWords immediately, with
///     a stale SAR user preference unable to override;
///   * currency definition guarantee — symbol/fraction at rate 1.
/// Rollover acceptance lives in RolT. Windows proof still owed.
/// </summary>
public sealed class CoCurT : IDisposable
{
    private readonly List<string> _dbs = new();

    public void Dispose()
    {
        AppState.ClearCompany();
        SqliteConnection.ClearAllPools();
        foreach (var db in _dbs)
            if (File.Exists(db)) File.Delete(db);
    }

    [Fact]
    public void Guard_NoSarSypDefault_OutsideLegitimateList()
    {
        var root = FindRepoRoot();
        // Declared legitimate: catalogs and Saudi-specific packs
        // describe SAR/SYP; they never default a document to them.
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "app/Common.cs",               // currency catalog
            "app/SvcApp/EinvSvc.cs",       // Saudi ZATCA currency rule
            "app/SvcApp/EinvXml.cs",       // Saudi ZATCA XML (SAR by law)
            "app/SvcApp/TaxEngine.cs",      // Saudi tax pack
            "app/SvcApp/NumWords.cs",       // amount-in-words catalog
            "app/UsrPref.cs",              // supported-codes list only
            "app/Views/MatMoveWin.cs",     // neighbour-currency lists
            "app/Views/MatCard.xaml.cs",   // currency option catalog
            "src/Infra/CoCur.cs",          // symbol/fraction catalog
        };
        var offenders = new List<string>();
        foreach (var area in new[] { "app", "src" })
        foreach (var file in Directory.GetFiles(
                     Path.Combine(root, area), "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (rel.Contains("/obj/") || rel.Contains("/bin/")) continue;
            var text = File.ReadAllText(file);
            if (!text.Contains("\"SAR\"") && !text.Contains("\"SYP\"")
                && !text.Contains("'SAR'") && !text.Contains("'SYP'"))
                continue;
            if (!allowed.Contains(rel))
                offenders.Add(rel);
        }
        Assert.True(offenders.Count == 0,
            "SAR/SYP literal outside the legitimate catalog list (2.11 guard): "
            + string.Join(", ", offenders));

        // Even in allowed files, no fallback-to-SAR pattern may return.
        foreach (var rel in allowed)
        {
            var text = File.ReadAllText(Path.Combine(root, rel));
            Assert.DoesNotContain("? \"SAR\"", text);
            Assert.DoesNotContain("?? \"SAR\"", text);
            Assert.DoesNotContain("? \"SYP\"", text);
            Assert.DoesNotContain("?? \"SYP\"", text);
        }

        // The competing sources stay bound to the company currency.
        var shell = File.ReadAllText(Path.Combine(root, "app/SvcApp/ShellContext.cs"));
        Assert.Contains("CurrencyCode => CoCcy.Code()", shell);
        Assert.DoesNotContain("UsrPref.Load().CurrencyCode",
            File.ReadAllText(Path.Combine(root, "app/Views/InvoiceWin.cs")));
    }

    [Fact]
    public void BlankMeansCompany_ExplicitWins_MissingFailsClosed()
    {
        Assert.Equal("KWD", CoCur.OrCompany("", "KWD"));
        Assert.Equal("KWD", CoCur.OrCompany(null, " kwd "));
        Assert.Equal("USD", CoCur.OrCompany("usd", "KWD"));
        Assert.Throws<InvalidOperationException>(() => CoCur.OrCompany("", ""));
        Assert.Throws<InvalidOperationException>(() => CoCur.OrCompany(null, null));
        var (nameEn, _, symbol, fraction) = CoCur.Catalog("KWD");
        Assert.Equal("Kuwaiti Dinar", nameEn);
        Assert.False(string.IsNullOrWhiteSpace(symbol));
        Assert.False(string.IsNullOrWhiteSpace(fraction));
    }

    [Fact]
    public void LiveSwitch_KwdThenAedThenBack_PreferenceCannotOverride()
    {
        var kwdDb = MakeCompanyDb("KW1", "KWD");
        var aedDb = MakeCompanyDb("AE1", "AED");

        // A stale SAR preference must never win over the company,
        // and a fresh preference carries no assumed currency.
        Assert.Equal(string.Empty, new UsrPref().CurrencyCode);
        UsrPref.Load().CurrencyCode = "SAR";

        OpenCompany(kwdDb, "KW1");
        Assert.Equal("KWD", CoCcy.Code());
        Assert.Equal("KWD", ShellContext.CurrencyCode);
        Assert.Equal("KWD", CoCcy.OrCompany(""));
        Assert.Contains("Dinar", NumWords.ToWords(1.250m, ""));
        Assert.Contains("Fils", NumWords.ToWords(1.250m, ""));

        OpenCompany(aedDb, "AE1");
        Assert.Equal("AED", CoCcy.Code());
        Assert.Equal("AED", ShellContext.CurrencyCode);

        OpenCompany(kwdDb, "KW1");
        Assert.Equal("KWD", CoCcy.Code());

        AppState.ClearCompany();
        Assert.Equal(string.Empty, CoCcy.Code());
        Assert.Throws<InvalidOperationException>(() => CoCcy.Require());
    }

    [Fact]
    public void EnsureDefinition_SymbolFractionRateOne_Idempotent()
    {
        var db = MakeCompanyDb("KW1", "KWD", withCurrencyTables: true);
        using var connection = new SqliteConnection($"Data Source={db}");
        connection.Open();
        CoCur.EnsureDefinition(connection, null, "SQLite", "KW1", "KWD",
            "test", new DateOnly(2027, 1, 1));
        CoCur.EnsureDefinition(connection, null, "SQLite", "KW1", "KWD",
            "test", new DateOnly(2027, 1, 1));
        Assert.Equal("1", Scalar(connection,
            "SELECT CAST(COUNT(*) AS TEXT) FROM currencies WHERE company_id='KW1' AND code='KWD'"));
        Assert.Equal("1", Scalar(connection,
            "SELECT CAST(COUNT(*) AS TEXT) FROM currency_rates WHERE company_id='KW1' AND currency_code='KWD' AND rate=1"));
        Assert.False(string.IsNullOrWhiteSpace(Scalar(connection,
            "SELECT symbol FROM currencies WHERE code='KWD'")));
        Assert.False(string.IsNullOrWhiteSpace(Scalar(connection,
            "SELECT fraction_name FROM currencies WHERE code='KWD'")));
        Assert.Equal("0", Scalar(connection,
            "SELECT CAST(COUNT(*) AS TEXT) FROM currencies WHERE code='SAR'"));
    }

    [Fact]
    public void GridFill_RepaintIsCoalesced_NotPerScrollEvent()
    {
        // Ultimate 1.3 residual: schedule-fill repaint must coalesce
        // scroll/size/items storms into one queued rebuild per grid.
        var text = File.ReadAllText(Path.Combine(FindRepoRoot(), "app/GrdTbB.cs"));
        Assert.Contains("QueueScheduleFill", text);
        Assert.Contains("DispatcherPriority.Render", text);
        Assert.Contains("ScheduleFillPending", text);
        // Event handlers queue; only the queued action rebuilds.
        Assert.DoesNotContain("Grid_ScheduleFillScrollChanged(object sender, ScrollChangedEventArgs e)\n    {\n        if (e.VerticalChange == 0)\n            return;\n        var grid = FindAncestorDataGrid(sender as DependencyObject);\n        if (grid != null && GetEnableScheduleFill(grid))\n            RebuildScheduleFill(grid);", text);
    }

    private string MakeCompanyDb(string code, string currency, bool withCurrencyTables = false)
    {
        var path = Path.Combine(Path.GetTempPath(), $"shoutech-cocur-{Guid.NewGuid():N}.db");
        _dbs.Add(path);
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            CREATE TABLE companies (company_id TEXT, company_code TEXT, currency_code TEXT);
            INSERT INTO companies VALUES ('{Guid.NewGuid():D}', '{code}', '{currency}');
            """ + (withCurrencyTables ? """
            CREATE TABLE currencies (id TEXT PRIMARY KEY, company_id TEXT, code TEXT,
                name_en TEXT, name_ar TEXT, symbol TEXT, fraction_name TEXT,
                is_active INTEGER, is_deleted INTEGER DEFAULT 0, created_by TEXT);
            CREATE TABLE currency_rates (id TEXT PRIMARY KEY, company_id TEXT,
                currency_code TEXT, rate_date TEXT, rate REAL, created_by TEXT);
            """ : string.Empty);
        cmd.ExecuteNonQuery();
        return path;
    }

    private static void OpenCompany(string dbPath, string code)
    {
        var settings = AppCfgSvc.Current;
        settings.ConnectionStrings["Default"] = new ConnectionStringSettings
        {
            Provider = "SQLite",
            ConnectionString = dbPath
        };
        settings.Database ??= new DatabaseSettings();
        settings.Database.DefaultProvider = "SQLite";
        AppState.SetCompany(code, code, code);
    }

    private static string Scalar(SqliteConnection connection, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToString(cmd.ExecuteScalar(),
            System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
