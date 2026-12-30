using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.Data.Sqlite;
using ShouTech.App;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

/// <summary>Stale-column guards (data audit 2026-12-18): queries
/// must name columns the migrated schema actually has —
/// warehouses.warehouse_code (not code), currency_rates without
/// is_deleted, companies.company_id/company_code (not id/code) —
/// purchase returns must persist condition/reason (migration
/// 193), and a barcode on unit 20 (units_json only, beyond the
/// legacy five) must resolve to that unit at its own price.</summary>
public sealed class StlColT
{
    private const string Company = "TEST-STALE";

    private static string Read(params string[] parts)
        => File.ReadAllText(Path.Combine(FindRepoRoot(), Path.Combine(parts)))
            .Replace("\r\n", "\n");

    private static string Segment(string text, string start, string end)
    {
        var from = text.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, start);
        var to = text.IndexOf(end, from, StringComparison.Ordinal);
        Assert.True(to > from, end);
        return text[from..to];
    }

    [Fact]
    public void WarehouseDeleteGuardUsesWarehouseCode()
    {
        var inventory = Read("app", "SvcApp", "Inventory.cs");
        Assert.Contains(
            "parent_code = (SELECT warehouse_code FROM warehouses", inventory);
        Assert.DoesNotContain("SELECT code FROM warehouses", inventory);
    }

    [Fact]
    public void CurrencyRateDoesNotFilterOnMissingIsDeleted()
    {
        var segment = Segment(
            Read("app", "SvcApp", "WarnGate.cs"),
            "public static decimal? CurrencyRate",
            "private static bool IsStockOut");
        Assert.Contains("FROM currency_rates", segment);
        Assert.DoesNotContain("is_deleted", segment);
    }

    [Fact]
    public void RecycleBinCompanyLookupHasNoDeadProbeOrSilentCatch()
    {
        var segment = Segment(
            Read("app", "SvcApp", "RcyBnS.cs"),
            "private static async Task<object?> FindCompanyIdAsync(",
            "private static void LogOperation");
        Assert.Contains(
            "SELECT company_id FROM companies WHERE company_code = @code",
            segment);
        Assert.DoesNotContain("FROM companies WHERE code", segment);
        Assert.DoesNotContain("catch", segment);
    }

    [Fact]
    public void PurchaseReturnColumnsShipInBothProviderBundles()
    {
        foreach (var provider in new[] { "sqlite", "postgresql" })
        {
            var bundle = Read("dba", "mig", provider, "pur.sql");
            var segment = Segment(bundle,
                "-- @shoutech-migration 193_purchase_return_condition_reason.sql",
                "return_reason_code TEXT;");
            foreach (var column in new[]
                     {
                         "purchase_documents ADD COLUMN",
                         "return_reason_code", "return_source_kind",
                         "no_invoice", "inspection_status", "approval_status",
                         "purchase_document_lines", "return_condition"
                     })
                Assert.Contains(column, segment + bundle[
                    bundle.IndexOf("193_purchase_return", StringComparison.Ordinal)..]);
            // dba/mig/source duplicates were removed 2026-12-25;
            // the shipped bundle segment is the canonical SQL.
            var migration = ShouTech.Infrastructure.MigrationBundleReader.Load(
                    Path.Combine(FindRepoRoot(), "dba", "mig", provider))
                .Single(m => m.Id == "193_purchase_return_condition_reason.sql").Sql;
            Assert.Contains("return_condition", migration);
        }
        var manifest = Read("dba", "mig", "checksums.json");
        Assert.Contains("193_purchase_return_condition_reason.sql", manifest);
    }

    [Fact]
    public void TaxSvcSearchesUnitsJsonBarcodesThroughUnitsOf()
    {
        var tax = Read("app", "SvcApp", "TaxSvc.cs");
        Assert.Contains("LOWER(COALESCE(units_json,'')) LIKE $unitBarcode", tax);
        Assert.Contains("MatRepo.UnitsOf(item)", tax);
    }

    [Fact]
    public void MigratedSchemaMatchesTheGuardedQueries()
    {
        using var ctx = CreateContext();
        Assert.Contains("warehouse_code", ctx.Columns("warehouses"));
        Assert.DoesNotContain("code", ctx.Columns("warehouses"));
        Assert.DoesNotContain("is_deleted", ctx.Columns("currency_rates"));
        Assert.Contains("company_id", ctx.Columns("companies"));
        Assert.Contains("company_code", ctx.Columns("companies"));
        Assert.DoesNotContain("id", ctx.Columns("companies"));
        Assert.DoesNotContain("code", ctx.Columns("companies"));
        foreach (var column in new[]
                 {
                     "return_reason_code", "return_source_kind", "no_invoice",
                     "inspection_status", "approval_status"
                 })
            Assert.Contains(column, ctx.Columns("purchase_documents"));
        Assert.Contains("return_condition", ctx.Columns("purchase_document_lines"));
        Assert.Contains("return_reason_code", ctx.Columns("purchase_document_lines"));
    }

    [Fact]
    public void CurrencyRateReadsStoredRate()
    {
        using var ctx = CreateContext();
        ctx.Execute(
            "INSERT INTO currency_rates (id, company_id, currency_code, rate_date, rate) " +
            $"VALUES ('r1', '{Company}', 'USD', '2026-01-01', 3.75);");
        Assert.Equal(3.75m,
            WarnGate.CurrencyRate("USD", new DateOnly(2026, 1, 2)));
    }

    [Fact]
    public void TwentiethUnitBarcodeResolvesUnitAndPrice()
    {
        using var ctx = CreateContext();
        var units = string.Join(",", Enumerable.Range(1, 20).Select(i =>
            $"{{\"UnitName\":\"U{i:00}\",\"Factor\":{i}," +
            $"\"Barcode\":\"BC-{i:00}\",\"PriceSale\":{100 + i}}}"));
        ctx.Execute(
            "INSERT INTO items (company_id, code, name, default_unit, unit1, " +
            "unit1_barcode, unit2, unit2_barcode, unit3, unit3_barcode, " +
            "unit4, unit4_barcode, unit5, unit5_barcode, price_list, " +
            "units_json, is_deleted) VALUES " +
            $"('{Company}', 'MAT-20', 'Twenty units', 'U01', 'U01', 'BC-01', " +
            "'U02', 'BC-02', 'U03', 'BC-03', 'U04', 'BC-04', 'U05', 'BC-05', " +
            $"101, '[{units}]', 0);");

        var match = TaxSvc.MatchItem("BC-20");
        Assert.NotNull(match);
        Assert.Equal(TaxSvc.ItemMatchKind.Exact, match!.Kind);
        Assert.Equal("MAT-20", match.Code);
        Assert.Equal("U20", match.Unit);
        Assert.Equal(120m, match.Price);

        var resolved = TaxSvc.ResolveItem("BC-20");
        Assert.NotNull(resolved);
        Assert.Equal("U20", resolved!.Value.Unit);
        Assert.Equal(120m, resolved.Value.Price);

        // A legacy-five barcode still resolves to its own unit/price.
        var third = TaxSvc.MatchItem("BC-03");
        Assert.NotNull(third);
        Assert.Equal("U03", third!.Unit);
        Assert.Equal(103m, third.Price);
    }

    private sealed class Ctx : IDisposable
    {
        private readonly string _path;
        private readonly FieldInfo _settingsField;
        private readonly object? _oldSettings;
        private readonly string? _oldCompany;

        public Ctx(string path, FieldInfo settingsField,
            object? oldSettings, string? oldCompany)
        {
            _path = path;
            _settingsField = settingsField;
            _oldSettings = oldSettings;
            _oldCompany = oldCompany;
        }

        public HashSet<string> Columns(string table)
        {
            using var connection = new SqliteConnection($"Data Source={_path}");
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"PRAGMA table_info({table});";
            using var reader = cmd.ExecuteReader();
            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (reader.Read()) columns.Add(reader.GetString(1));
            return columns;
        }

        public void Execute(string sql)
        {
            using var connection = new SqliteConnection($"Data Source={_path}");
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        public void Dispose()
        {
            _settingsField.SetValue(null, _oldSettings);
            AppState.CurrentCompanyCode = _oldCompany;
            SqliteConnection.ClearAllPools();
            if (File.Exists(_path)) File.Delete(_path);
        }
    }

    private static Ctx CreateContext()
    {
        var path = Path.Combine(Path.GetTempPath(),
            $"shoutech-stale-{Guid.NewGuid():N}.sqlite3");
        var settingsField = typeof(AppCfgSvc).GetField(
            "_settings", BindingFlags.NonPublic | BindingFlags.Static)!;
        var oldSettings = settingsField.GetValue(null);
        var oldCompany = AppState.CurrentCompanyCode;
        try
        {
            settingsField.SetValue(null, new AppSetng
            {
                Database = new DatabaseSettings { DefaultProvider = "Sqlite" },
                ConnectionStrings = new Dictionary<string, ConnectionStringSettings>
                {
                    ["Default"] = new()
                    {
                        Provider = "Sqlite",
                        ConnectionString = $"Data Source={path};"
                    }
                }
            });
            AppState.CurrentCompanyCode = Company;
            TstMig.ApplySqliteMigrations(path);
            return new Ctx(path, settingsField, oldSettings, oldCompany);
        }
        catch
        {
            settingsField.SetValue(null, oldSettings);
            AppState.CurrentCompanyCode = oldCompany;
            throw;
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null &&
               !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName
            ?? throw new InvalidOperationException("repo root not found");
    }
}
