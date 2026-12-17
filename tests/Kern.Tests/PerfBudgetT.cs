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
    private const int MaxTrackedFiles = 976; // +2026-12-17 slices: 3 guard-test files, 4 migration sources, 2 gap docs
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
}
