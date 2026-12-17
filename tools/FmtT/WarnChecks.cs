using Microsoft.Data.Sqlite;
using ShouTech.App;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using ShouTech.Domain;
using ShouTech.Infrastructure;

/// <summary>Sections W+X (ALAMEEN_OPTIONS_STUDY):
/// W — the pure warning/options evaluators: every toggle changes
///     its outcome in both directions.
/// X — the real stores against a migrated SQLite database:
///     company options round-trip, the operations lock refusing
///     a posting date (ACC-5031), and duplicate material names
///     refused only when the company option is off.</summary>
internal static class WarnChecks
{
    public static void RunPure(Action<string, bool, string> check)
    {
        var today = new DateOnly(2026, 12, 2);
        var all = new WarnSettings(true, true, true, true, true, true, true,
            true, true, true, true, true, true, true, true);
        var none = new WarnSettings(false, false, false, false, false, false, false,
            false, false, false, false, false, false, false, false);

        check("W1 confirm-save toggle gates the save prompt",
            WarnEval.ShouldConfirmSave(all, false) && !WarnEval.ShouldConfirmSave(none, false), "");
        check("W2 confirm-edit toggle gates the edit prompt separately",
            WarnEval.ShouldConfirmSave(all, true) && !WarnEval.ShouldConfirmSave(none, true), "");
        check("W3 date-before-today fires only when enabled",
            WarnEval.DateWarnings(all, today.AddDays(-1), today).Count == 1
            && WarnEval.DateWarnings(none, today.AddDays(-1), today).Count == 0
            && WarnEval.DateWarnings(all, today, today).Count == 0, "");
        check("W4 payment-exceeds-debt fires only when enabled",
            WarnEval.PaymentWarnings(all, 150m, 100m).Count == 1
            && WarnEval.PaymentWarnings(none, 150m, 100m).Count == 0
            && WarnEval.PaymentWarnings(all, 100m, 100m).Count == 0, "");
        check("W5 duplicate material fires only when enabled",
            WarnEval.DuplicateMaterialWarnings(all, new[] { "A", "B", "A" }).Count == 1
            && WarnEval.DuplicateMaterialWarnings(none, new[] { "A", "B", "A" }).Count == 0, "");

        var stock = new[] { new StockLineFact("M1", 30m, 20m, 0m, 5m, 100m, 25m, true) };
        var stockHits = WarnEval.StockWarnings(all, stock).Select(h => h.Kind).ToHashSet();
        check("W6 stock warnings cover empty warehouse, negative, below-minimum, order limit",
            stockHits.Contains("Warn.WarehouseEmpty") && stockHits.Contains("Warn.NegativeStock")
            && stockHits.Contains("Warn.StockBelowMin") && stockHits.Contains("Warn.StockBelowReorder")
            && WarnEval.StockWarnings(none, stock).Count == 0, string.Join(",", stockHits));
        var aboveMax = new[] { new StockLineFact("M2", 0m, 150m, 150m, 0m, 100m, 0m, true) };
        check("W7 above-maximum fires only when enabled",
            WarnEval.StockWarnings(all, aboveMax).Any(h => h.Kind == "Warn.StockAboveMax")
            && WarnEval.StockWarnings(none, aboveMax).Count == 0, "");
        check("W8 service lines never raise stock warnings",
            WarnEval.StockWarnings(all, new[] { new StockLineFact("S1", 5m, 0m, 0m, 0m, 0m, 0m, false) }).Count == 0, "");

        var journal = new[]
        {
            new JournalLineFact("1010", "", "CC1", 100m, 0m),
            new JournalLineFact("1010", "rent", "CC1", 0m, 60m),
            new JournalLineFact("1020", "x", "CC2", 0m, 40m)
        };
        var journalHits = WarnEval.JournalWarnings(all, journal).Select(h => h.Kind).ToHashSet();
        check("W9 journal warnings cover duplicate account, narration, cost-center imbalance",
            journalHits.Contains("Warn.DuplicateAccount") && journalHits.Contains("Warn.AccountNoNarration")
            && journalHits.Contains("Warn.CostCenterImbalance")
            && WarnEval.JournalWarnings(none, journal).Count == 0, string.Join(",", journalHits));
        check("W10 equivalence-rate confirm detects a changed rate",
            WarnEval.EquivRateChanged(1.5m, 1.6m) && !WarnEval.EquivRateChanged(1.5m, 1.5m), "");

        var lockDate = new DateOnly(2026, 11, 30);
        var opsLock = new OpsLock(lockDate, 0, false);
        var opsLockGrace = new OpsLock(lockDate, 5, false);
        check("W11 operations lock refuses dates before the lock, grace extends it back",
            opsLock.IsLocked(lockDate.AddDays(-1), false)
            && !opsLock.IsLocked(lockDate, false)
            && !opsLock.IsLocked(lockDate.AddDays(1), false)
            && opsLockGrace.IsLocked(lockDate.AddDays(-6), false)
            && !opsLockGrace.IsLocked(lockDate.AddDays(-5), false)
            && !OpsLock.None.IsLocked(lockDate, false), "");
        check("W12 manager exemption follows the enforce-on-manager flag",
            !opsLock.IsLocked(lockDate.AddDays(-1), true)
            && new OpsLock(lockDate, 0, true).IsLocked(lockDate.AddDays(-1), true), "");

        check("W13 price basis resolves Max/Middle/LastPurchase with card fallback",
            PriceBasisEval.Resolve(PriceBasis.Max, 10m, 8m, 9m, 12m) == 12m
            && PriceBasisEval.Resolve(PriceBasis.Middle, 10m, 8m, 9m, 12m) == 8m
            && PriceBasisEval.Resolve(PriceBasis.LastPurchase, 10m, 8m, 9m, 12m) == 9m
            && PriceBasisEval.Resolve(PriceBasis.Middle, 10m, 0m, 0m, 0m) == 10m, "");

        check("W14 search match: contains default, word-beginnings opt-in",
            SearchMatch.Matches("olive oil", "liv", false)
            && !SearchMatch.Matches("olive oil", "liv", true)
            && SearchMatch.Matches("olive oil", "oil", true)
            && SearchMatch.Matches("olive oil", "oli", true), "");

        var requireAll = CompanyOptions.Defaults with
        {
            RequireWarehousePerLine = true,
            RequireExpiryPerLine = true,
            RequireClassPerLine = true,
            RequireCostCenterPerLine = true
        };
        var lineFacts = new[]
        {
            new LineRequireEval.LineFacts("M1", null, null, null, null, true, true),
            new LineRequireEval.LineFacts("M2", "1", new DateOnly(2027, 1, 1), "Food", "CC1", true, true)
        };
        check("W15 per-line requirements stop incomplete lines only",
            LineRequireEval.Evaluate(requireAll, lineFacts).Count == 4
            && LineRequireEval.Evaluate(CompanyOptions.Defaults, lineFacts).Count == 0, "");

        var d = NumFmtSettings.Defaults;
        check("W16 thousands character governs grouping",
            NumFmt.FormatValue(1234567.5m, 2, d with { ThousandsChar = "." }) == "1.234.567.50"
            && NumFmt.FormatValue(1234567.5m, 2, d) == "1,234,567.50", "");
        check("W17 zero-as-symbol governs zero rendering",
            NumFmt.FormatValue(0m, 2, d with { ZeroAsSymbol = true }) == "—"
            && NumFmt.FormatValue(0m, 2, d) == "0.00"
            && NumFmt.FormatValue(5m, 2, d with { ZeroAsSymbol = true }) == "5.00", "");
        NumFmt.Current = d with { EquivDigits = 5 };
        var rate5 = NumFmt.FormatRate(1.23456789m);
        NumFmt.Current = d with { EquivDigits = 2 };
        var rate2 = NumFmt.FormatRate(1.23456789m);
        NumFmt.Current = d;
        check("W18 equivalence rate uses its own decimals",
            rate5 == "1.23457" && rate2 == "1.23", rate5 + "/" + rate2);
    }

    public static void RunDb(Action<string, bool, string> check)
    {
        RunDbAsync(check).GetAwaiter().GetResult();
    }

    private static async Task RunDbAsync(Action<string, bool, string> check)
    {
        const string company = "WRNH";
        var root = Path.Combine(Path.GetTempPath(), "warn-harness-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "warn.db");

        var migration = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
        check("X0 schema migrates (through 144)", migration.Success, migration.Message);

        var settings = AppCfgSvc.Current;
        settings.ConnectionStrings["Default"] = new ConnectionStringSettings { Provider = "SQLite", ConnectionString = dbPath };
        settings.Database ??= new DatabaseSettings();
        settings.Database.DefaultProvider = "SQLite";
        AppState.SetCompany(company, "Warn Harness Co", "Warn Harness Co");

        var saved = CompanyOptions.Defaults with
        {
            OpsLockDate = new DateOnly(2026, 11, 30),
            OpsLockGraceDays = 2,
            OpsLockEnforceManager = true,
            RequireWarehousePerLine = true,
            AllowDuplicateMaterialName = false,
            ExpiryFifo = true
        };
        CoOptSvc.Save(saved, "harness");
        check("X1 company options save", true, "");
        var loaded = CoOptSvc.Load();
        check("X2 company options round-trip",
            loaded.OpsLockDate == saved.OpsLockDate && loaded.OpsLockGraceDays == 2
            && loaded.OpsLockEnforceManager && loaded.RequireWarehousePerLine
            && !loaded.AllowDuplicateMaterialName && loaded.ExpiryFifo
            && loaded.RestorePriceOnUnitChange, "");

        var companyGuid = Guid.NewGuid();
        using var connection = new SqliteConnection($"Data Source={dbPath};");
        connection.Open();
        using (var seed = connection.CreateCommand())
        {
            seed.CommandText = $"INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en) VALUES ('{companyGuid:D}', '{company}', 'Warn Co', 'Warn Co');";
            seed.ExecuteNonQuery();
        }
        using var tx = connection.BeginTransaction();
        string? lockCode = null;
        try
        {
            GlPosting.EnsureOpsLock(connection, tx, "SQLite", companyGuid, new DateOnly(2026, 11, 27), "clerk");
        }
        catch (AppError ex) { lockCode = ex.Code; }
        check("X3 operations lock refuses a locked date with ACC-5031",
            lockCode == ErrorCodes.OperationsLocked, lockCode ?? "no refusal");
        string? graceCode = null;
        try
        {
            GlPosting.EnsureOpsLock(connection, tx, "SQLite", companyGuid, new DateOnly(2026, 11, 29), "clerk");
        }
        catch (AppError ex) { graceCode = ex.Code; }
        check("X4 dates inside the grace window pass", graceCode is null, graceCode ?? "");
        tx.Rollback();

        var first = new MatRepo.MatRec { Code = "W001", Name = "Warn Widget" };
        MatRepo.Save(first, true);
        string? dupCode = null;
        try
        {
            MatRepo.Save(new MatRepo.MatRec { Code = "W002", Name = "Warn Widget" }, true);
        }
        catch (AppError ex) { dupCode = ex.Code; }
        check("X5 duplicate material name refused when the option is off (INV-6019)",
            dupCode == ErrorCodes.DuplicateMaterialName, dupCode ?? "no refusal");

        CoOptSvc.Save(saved with { AllowDuplicateMaterialName = true }, "harness");
        var allowed = MatRepo.Save(new MatRepo.MatRec { Code = "W003", Name = "Warn Widget" }, true);
        check("X6 duplicate material name allowed when the option is on",
            allowed.Id > 0, "");
    }
}
