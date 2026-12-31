using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Performance budgets (owner regression 2026-12-16: build 524 s,
/// startup 109 s after the Dec-16 central-grid/ms-form merges).
/// These guards make the regression class impossible to reintroduce
/// silently: file/XAML counts are capped, the startup path may not
/// do database work before the splash, central window passes may not
/// walk realized grid rows, and the build may not regain the
/// analyzer/package weight that made the WPF wpftmp pass dominate.
/// Raising a budget is a deliberate, reviewed change to this file.
/// </summary>
public sealed class PerfBudgetT
{
    // 952 tracked files at 477f775a + Directory.Build.targets,
    // ShouTech.slnx and this guard = 962 after fix slices (new guard tests + migration 186). packaging -> pkg is a
    // rename, not an addition.
    // 987 at 2026-12-17 POS integration (973 at f7f305d0 when the
    // 976 budget was set, +15 -1): InvPayWin + PayMethW windows,
    // 10 migration sources (189 invoice-payment-allocations /
    // pos-split-knet / pos-layout, 190 pos-term return protection,
    // 191 pos-term touch fields; each SQLite+PostgreSQL parity
    // pair), POS_LAYOUT doc, CmbDispT + PosLayoutT guard tests,
    // minus the deleted root ShouTech.slnx. No dead/consolidatable
    // file among them; budget = actual count, no headroom.
    // 988 same day: + MatCardT guard test (MatCard layout fix).
    // 2026-12-18: +12 deliberate (v3 barcode designer surface/
    // renderer, 8 shipped encrypted barcode designs, report/
    // barcode/warehouse guard tests, stock-count research).
    // +6: inventory settlement service/window/tests/migrations
    // and items-directory research (Man 2026-12-18).
    // +1: item-movement comparison doc (Man 2026-12-18).
    // +2: migration 194 scale-barcode mode sources (SQLite+PG).
    // 2026-12-23: +16 deliberate (shared-critical fix slices:
    // migrations 196/197/198 sources SQLite+PG = 6, WriteGate +
    // GuardedDb + DbGuard central license gate = 3, ItmStk +
    // Passcode = 2, guard/regression tests PgSqlT + ScInvT +
    // ScMonT + ScSecT + WrtGateT = 5). Each is a distinct
    // mechanism or its regression proof; none consolidatable
    // without merging unrelated layers. Budget = actual, no
    // headroom.
    // 2026-12-24: +2 migration 199 sources (SQLite+PG) dropping
    // the unit usage/customer-price columns (Man 2026-12-24).
    // 2026-12-24: +4 deliberate (row-number/audit-mark batch:
    // migration 201 sources SQLite+PG, comparison doc, RowNumT
    // guard test). Budget = actual, no headroom.
    // 2026-12-24: +5 deliberate (price slice 40a69ab4, budget
    // not raised then: migration 200 sources SQLite+PG,
    // CustPrice service, CustPriceT guard test, customer-price
    // doc) and +2 migration 202 sources (SQLite+PG) for the
    // Phenix basic-unit marker. Budget = actual, no headroom.
    // 2026-12-24: +2 migration 203 sources (SQLite+PG) dropping
    // distributor/supplier prices (Man 2026-12-24).
    // 2026-12-24: +3 multi-branch sync (svc/SyncApi.cs central
    // receiver + migration 204 sources SQLite+PG, Man 2026-12-24).
    // 2026-12-25 review fix: count had reached 1104 > 1070.
    // dba/mig/source held 90 files byte-identical to the shipped
    // bundle segments (verified segment-by-segment); deleting
    // those duplicates (tests now read the bundle segment via
    // MigrationBundleReader, the canonical SQL) brings the tree
    // to 1014 with the budget unchanged at 1070. The new 198z
    // legacy-price-archive migration appends to the existing
    // card bundles, adding no file.
    // 2026-12-25: base had already reached 1062 tracked files from
    // parallel batches without raising this budget; +2 migration 207
    // sources (SQLite+PG, fixed-asset accounts/schedule, Man
    // 2026-12-25). Budget = actual count, no headroom.
    // 2026-12-25 architecture/file-budget stage: count had reached
    // 1103 tracked (over this cap) from parallel batches; family
    // consolidation (domain entities, application services,
    // repository contracts, licence/lookup helpers) and moving
    // SeqSvc into Infra removed 39 files without raising the
    // cap. Consolidate first before adding new files.
    // 2026-12-30 sync: +1 for FinIntWin.cs, the financial
    // intelligence center that existed only on reduce; wired into
    // the ribbon and completed (localization, FinClass aggregate)
    // during the merge instead of being dropped.
    private const int MaxTrackedFiles = 1071;
    private const int MaxXamlFiles = 30;
    private const int MaxAppCsFiles = 335;

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj"))
                && Directory.Exists(Path.Combine(dir.FullName, "pkg")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Repository root not found above test output.");
    }

    // Guards check executable/markup content, not prose: a comment
    // explaining why a call/package was removed must not trip them.
    private static string StripComments(string text)
    {
        var lines = text.Split('\n')
            .Select(l =>
            {
                var i = l.IndexOf("//", StringComparison.Ordinal);
                return i >= 0 ? l[..i] : l;
            });
        var joined = string.Join('\n', lines);
        return System.Text.RegularExpressions.Regex.Replace(
            joined, "<!--.*?-->", "", System.Text.RegularExpressions.RegexOptions.Singleline);
    }

    private static IEnumerable<string> RepoFiles(string root)
    {
        foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            var parts = rel.Split('/');
            // "build" is the CI cmake tree (build/sec), TestResults
            // the trx output: generated, never tracked source.
            if (parts.Any(p => p is ".git" or "bin" or "obj" or ".vs" or "build"
                    or "TestResults" or "ShouTech.ERP.Com"))
                continue;
            if (rel.EndsWith("_wpftmp.csproj", StringComparison.OrdinalIgnoreCase))
                continue;
            yield return rel;
        }
    }

    [Fact]
    public void FileAndXamlBudgetsHold()
    {
        var root = RepoRoot();
        var files = RepoFiles(root).ToList();
        Assert.True(files.Count <= MaxTrackedFiles,
            $"Tracked-file budget exceeded: {files.Count} > {MaxTrackedFiles}. " +
            "Consolidate or raise the budget deliberately in PerfBudgetT.");
        var xaml = files.Count(f => f.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase));
        Assert.True(xaml <= MaxXamlFiles,
            $"XAML budget exceeded: {xaml} > {MaxXamlFiles}. Every XAML file " +
            "feeds the WPF markup-compile (wpftmp) pass over the whole app.");
        var appCs = files.Count(f =>
            f.StartsWith("app/", StringComparison.Ordinal)
            && f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase));
        Assert.True(appCs <= MaxAppCsFiles,
            $"app/*.cs budget exceeded: {appCs} > {MaxAppCsFiles}. The app " +
            "project compiles twice (wpftmp + final); consolidate first.");
    }

    [Fact]
    public void StartupPathDoesNoDatabaseWorkBeforeSplash()
    {
        var root = RepoRoot();
        var app = File.ReadAllText(Path.Combine(root, "App.xaml.cs"));
        var onStartup = app.IndexOf("protected override void OnStartup", StringComparison.Ordinal);
        var hostInit = app.IndexOf("AppHost.Initialize(_serviceProvider)", StringComparison.Ordinal);
        Assert.True(onStartup >= 0 && hostInit > onStartup);
        var segment = StripComments(app[onStartup..hostInit]);
        Assert.DoesNotContain("SchemaBootstrapper.EnsureSchema", segment);
        Assert.DoesNotContain("InitializeAuditInfrastructureAsync", segment);
    }

    [Fact]
    public void CentralWindowPassesDoNotWalkRealizedGridRows()
    {
        var root = RepoRoot();
        var gridLayout = File.ReadAllText(
            Path.Combine(root, "app", "SvcApp", "GridLayoutBehavior.cs"));
        Assert.DoesNotContain("LayoutUpdated +=", gridLayout);
        var baseWin = File.ReadAllText(
            Path.Combine(root, "app", "Views", "BaseWin.cs"));
        Assert.Contains("never walk a grid's realized rows/cells", baseWin);
    }

    [Fact]
    public void BuildWeightBudgetsHold()
    {
        var root = RepoRoot();
        var csproj = StripComments(
            File.ReadAllText(Path.Combine(root, "ShouTech.ERP.csproj")));
        Assert.DoesNotContain("Serilog", csproj);
        Assert.DoesNotContain("Microsoft.Extensions.Hosting", csproj);
        Assert.Contains("AlwaysCompileMarkupFilesInSeparateDomain>false", csproj);
        // Owner-measured 2026-12-16: latest-recommended analyzers took
        // the build 98 s -> 699 s. Off in Debug/local, on in Release/CI.
        Assert.Contains(
            "<EnableNETAnalyzers Condition=\"'$(Configuration)' == 'Release'\">true</EnableNETAnalyzers>",
            csproj);
        foreach (var other in new[] { "svc/svc.csproj", "tools/StDevId/StDevId.csproj" })
            Assert.Contains("'$(Configuration)' == 'Release'",
                File.ReadAllText(Path.Combine(root, other)));
        var targets = File.ReadAllText(Path.Combine(root, "Directory.Build.targets"));
        Assert.Contains("RunAnalyzersDuringBuild", targets);
        Assert.Contains("ProduceReferenceAssembly", targets);
        // Owner defect 2026-12-17: root ShouTech.slnx beside the
        // csproj made plain `dotnet build` fail MSB1011 (more than
        // one project/solution). Root must hold exactly one build
        // entry; stale *_wpftmp cleanup in the csproj keeps it so.
        Assert.False(File.Exists(Path.Combine(root, "ShouTech.slnx")),
            "Root .slnx beside the .csproj makes plain dotnet build ambiguous (MSB1011).");
        Assert.Single(Directory.GetFiles(root, "*.csproj")
            .Concat(Directory.GetFiles(root, "*.slnx"))
            .Concat(Directory.GetFiles(root, "*.sln")));
    }

    // 2026-12-17 silent startup death: CopyLocalLockFileAssemblies=false
    // (perf round 51e0f013) left bin with only the project dlls; the
    // framework-dependent WinExe died at the first DI touch in
    // OnStartup with FileNotFoundException (0xE0434352), no splash, no
    // message, no log. These guards pin the output contract, the
    // earliest-possible handlers, and every no-silent-exit path.
    [Fact]
    public void StartupOutputCarriesNuGetRuntimeAssemblies()
    {
        var root = RepoRoot();
        var csproj = StripComments(
            File.ReadAllText(Path.Combine(root, "ShouTech.ERP.csproj")));
        Assert.Contains("<CopyLocalLockFileAssemblies>true</CopyLocalLockFileAssemblies>", csproj);
        Assert.DoesNotContain("<CopyLocalLockFileAssemblies>false</CopyLocalLockFileAssemblies>", csproj);
        Assert.Contains("<StartupObject>ShouTech.App.Program</StartupObject>", csproj);

        // Root-cause guard, landable in the tree: with
        // CopyLocalLockFileAssemblies=true (asserted above) every
        // referenced package's runtime assembly lands in bin, so
        // pin the package references whose dlls the framework-
        // dependent exe needs at first touch (DI + Abstractions
        // transitively, Sqlite, Npgsql, Dapper, Mvvm toolkit).
        foreach (var pkg in new[]
                 {
                     "Microsoft.Extensions.DependencyInjection",
                     "Microsoft.Data.Sqlite.Core", "SQLite3MC.PCLRaw.bundle", "Npgsql", "Dapper",
                     "CommunityToolkit.Mvvm"
                 })
            Assert.Contains($"PackageReference Include=\"{pkg}\"", csproj);

        // The CI smoke step additionally checked those dlls by name
        // in bin, but that workflow change cannot land yet: the
        // push token lacks workflow scope and the GitHub App lacks
        // workflows permission (403 verified 2026-12-17). The patch
        // is saved at workspace/proactivity/
        // windows-ci-smoke-guard.patch pending Man granting
        // workflow scope; restore the dll-name workflow assertions
        // when it lands. The landed workflow's early-exit throw is
        // still pinned here.
        var ci = File.ReadAllText(
            Path.Combine(root, ".github", "workflows", "windows-ci.yml"));
        Assert.Contains("exited before app startup", ci);
    }

    [Fact]
    public void StartupNeverExitsSilentlyBeforeVisibleWindow()
    {
        var root = RepoRoot();
        var app = StripComments(File.ReadAllText(Path.Combine(root, "App.xaml.cs")));

        // Handlers install before the App object / App.xaml exist.
        var main = app.IndexOf("public static int Main", StringComparison.Ordinal);
        var install = app.IndexOf("InstallEarliestHandlers()", main, StringComparison.Ordinal);
        var construct = app.IndexOf("new App()", main, StringComparison.Ordinal);
        Assert.True(main >= 0 && install > main && construct > install,
            "Program.Main must install crash handlers before constructing App.");
        Assert.Contains("ReportFatalStartupFailure(ex, \"Program.Main\")", app);
        Assert.Contains("DispatcherUnhandledException += Dispatcher_UnhandledException", app);

        // OnStartup is whole-body guarded with visible message + exit 1.
        var onStartup = app.IndexOf("protected override void OnStartup", StringComparison.Ordinal);
        var core = app.IndexOf("OnStartupCore(e)", onStartup, StringComparison.Ordinal);
        Assert.True(onStartup >= 0 && core > onStartup);
        Assert.Contains("ReportFatalStartupFailure(ex, \"App.OnStartup\")", app);

        // Fatal reporter: cataloged code, direct app-folder log append,
        // visible message, never throws.
        Assert.Contains("ErrorCodes.StartupFailed", app);
        Assert.DoesNotContain("\"errors.log\"", app);
        Assert.Contains("\"log.log\"", app);
        Assert.Contains("MessageBox.Show(body", app);

        // First-run language dialog FAILURE is not a silent cancel.
        Assert.Contains("langFailure", app);
        Assert.Contains("App.RunStartupSequence.FirstRunLanguage", app);
        Assert.DoesNotContain("Shutdown(); }", app);

        // Dispatcher errors with no visible window exit explicitly
        // instead of leaving an invisible zombie.
        Assert.Contains("ShouldExitAfterUnhandled(HasVisibleWindow())", app);

        var splash = StripComments(File.ReadAllText(
            Path.Combine(root, "app", "Views", "SplWin.xaml.cs")));
        // Hidden (SkipSplash) splash must not own modal dialogs.
        Assert.Contains("IsVisible ? this : null", splash);
        Assert.DoesNotContain("WpfApp.Current?.Shutdown();", splash);

        var gate = StripComments(File.ReadAllText(
            Path.Combine(root, "app", "SvcApp", "LicenseGate.cs")));
        // Attempts-exhausted license gate states the reason visibly.
        Assert.Contains("Attempts exhausted", File.ReadAllText(
            Path.Combine(root, "app", "SvcApp", "LicenseGate.cs")));
        Assert.Contains("DlgSvc.", gate);
        Assert.Contains("Window? owner", gate);
    }

    [Fact]
    public void ReportLoadOffUiThreadAndWindowSettleBudgets()
    {
        // Man 2026-12-31: windows froze on first open and needed
        // 1-2 s to settle on a strong PC; Al-Ameen opens a
        // 28,000-row statement/report in 4 s. ShouTech targets:
        // beat 4 s at 28,000 rows, settle instantly. Rendering
        // was already virtualized; materialization on the UI
        // thread was the freeze. Pin the structure that keeps
        // query + materialization + filters off the UI thread,
        // serialized so superseded loads cannot race, with
        // coalesced totals and lazy analysis.
        var root = RepoRoot();
        var rpt = File.ReadAllText(
            Path.Combine(root, "app", "Views", "RptBase.cs"));
        Assert.Contains(
            "protected virtual bool LoadOffUiThread => true;", rpt);
        Assert.Contains("SemaphoreSlim _loadGate", rpt);
        Assert.Contains("await _loadGate.WaitAsync(cts.Token);", rpt);
        Assert.Contains("_loadGate.Release();", rpt);
        // Common filters inside the worker, not after the await.
        var worker = rpt.IndexOf("await Task.Run(async () =>",
            StringComparison.Ordinal);
        var filters = rpt.IndexOf("ApplyCommonFilters(",
            worker, StringComparison.Ordinal);
        Assert.True(worker >= 0 && filters > worker,
            "ApplyCommonFilters must run inside the load worker.");
        Assert.Contains("ReportLoadTiming", rpt);
        Assert.Contains("EnableRowVirtualization = true", rpt);
        Assert.Contains("EnableColumnVirtualization = true", rpt);
        // Totals coalesced; analysis bound only on tab open.
        Assert.Contains("_totalsQueued", rpt);
        Assert.Contains("private void RenderTotalsNow()", rpt);
        Assert.Contains("_analysisDirty = true;", rpt);
        Assert.Contains("BindAnalysisNow();", rpt);
        // 28,000-row structure: no per-row UI work in the load
        // path and no unbounded materialization helper returns.
        Assert.DoesNotContain("Dispatcher.Invoke", rpt);
        // Window settle: grid-dominant layout runs once pre-paint,
        // never again in the deferred slices (4 slices -> 3).
        var baseWin = File.ReadAllText(
            Path.Combine(root, "app", "Views", "BaseWin.cs"));
        var slicesAt = baseWin.IndexOf("var slices = new Action[]",
            StringComparison.Ordinal);
        Assert.True(slicesAt >= 0);
        var slices = baseWin[slicesAt..baseWin.IndexOf(
            "var index = 0;", slicesAt, StringComparison.Ordinal)];
        Assert.DoesNotContain("ApplyGridDominantLayout();", slices);
        Assert.Contains("ApplyGridDominantLayout();",
            baseWin[..slicesAt]);
    }

    [Fact]
    public void StartupWaitsCannotRegress()
    {
        // Man live 2026-12-31: 3-4 MINUTE waits at company
        // creation, login, company indexing and main-window
        // opening, wait cursor throughout. Root causes pinned:
        // shared-cache schema locks between this process's own
        // connections, an encrypted company index parsed as plain
        // JSON (always empty -> database query + full background
        // index rebuild on every company-window load), unbounded
        // repeated WMI fingerprint queries, a history-table DDL
        // write on every company open, and a database query on
        // every main-window activation.
        var root = RepoRoot();

        var data = StripComments(File.ReadAllText(
            Path.Combine(root, "app", "SvcApp", "Data.cs")));
        Assert.DoesNotContain("SqliteCacheMode.Shared", data);
        Assert.Contains("SqliteCacheMode.Private", data);
        Assert.Contains("DefaultTimeout = 10", data);

        var comwin = StripComments(File.ReadAllText(
            Path.Combine(root, "app", "Views", "ComWin.xaml.cs")));
        Assert.Contains("CoLocalStore.ReadIndexFile(path)", comwin);
        Assert.DoesNotContain("TryRefreshIndexInBackgroundAsync", comwin);
        Assert.DoesNotContain("JsonDocument.Parse", comwin);
        Assert.Contains("StartupTiming.Mark(\"ComWinListLoaded\")", comwin);
        Assert.Contains("StartupTiming.Mark(\"CompanySchemaReady\")", comwin);

        var company = StripComments(File.ReadAllText(
            Path.Combine(root, "app", "SvcApp", "Company.cs")));
        Assert.Contains("knownPaths.Contains(Path.GetFullPath(f))", company);
        Assert.Contains("DefaultTimeout = 5", company);

        var fingerprint = StripComments(File.ReadAllText(
            Path.Combine(root, "app", "SvcApp", "Fingerprint.cs")));
        Assert.Contains("_cachedWindows", fingerprint);
        Assert.Contains("Timeout = TimeSpan.FromSeconds(3)", fingerprint);

        var schmig = StripComments(File.ReadAllText(
            Path.Combine(root, "app", "SvcApp", "SchMig.cs")));
        Assert.Contains("Schema already current", schmig);
        var probe = schmig.IndexOf("ReadAppliedAsync(connection, cancellationToken)", StringComparison.Ordinal);
        var ddl = schmig.IndexOf("EnsureHistoryTableAsync(connection, normalized, migrations, cancellationToken)", StringComparison.Ordinal);
        Assert.True(probe >= 0 && ddl > probe,
            "Ledger read (fast probe) must precede history-table DDL.");

        var mwin = StripComments(File.ReadAllText(
            Path.Combine(root, "app", "Views", "MWin.xaml.cs")));
        var shell = mwin.IndexOf("RefreshCompanyShellStateAsync", StringComparison.Ordinal);
        var shellEnd = mwin.IndexOf("ApplyCompanyShellState(bool", shell, StringComparison.Ordinal);
        Assert.DoesNotContain("HasCompaniesAsync", mwin[shell..shellEnd]);

        var splash = StripComments(File.ReadAllText(
            Path.Combine(root, "app", "Views", "SplWin.xaml.cs")));
        Assert.Contains("StartDeferredBackgroundWork", splash);
        Assert.DoesNotContain("CheckLicenseAsync", splash);
        Assert.DoesNotContain("Thread.Sleep", splash);
        Assert.Contains("StartupTiming.Mark(phase)", splash);
    }

    [Fact]
    public void CompanyOpenSchemaWorkOffUiThread()
    {
        // Man live 2026-12-23: company selection froze ~2 minutes
        // because EnsureSchema ran synchronously on the UI thread.
        var root = RepoRoot();
        var comwin = File.ReadAllText(Path.Combine(root, "app", "Views", "ComWin.xaml.cs"));
        Assert.Contains("EnsureSchemaAsync", comwin);
        Assert.DoesNotContain("SchemaBootstrapper.EnsureSchema(", comwin);
        var app = File.ReadAllText(Path.Combine(root, "App.xaml.cs"));
        Assert.Contains("Task.Run(() => EnsureSchema(provider, connectionString))", app);
    }
}
