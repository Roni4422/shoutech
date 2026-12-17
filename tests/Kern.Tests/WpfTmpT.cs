using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Kern.Tests;

/// <summary>WPF temp-project guard (owner report, 2026-12-16): markup
/// compilation generates ShouTech.ERP_&lt;hash&gt;_wpftmp.csproj beside
/// the real root project; a leftover from an interrupted/failed build
/// made a bare `dotnet run` in PowerShell fail with "more than one
/// project file". The build must delete stale *_wpftmp.csproj files
/// and the root must hold exactly one project (no root .slnx beside
/// the .csproj, owner defect 2026-12-17 MSB1011) so the documented
/// and CI plain `dotnet build` / `dotnet run` stay unambiguous.</summary>
public sealed class WpfTmpTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")) &&
                File.Exists(Path.Combine(dir.FullName, "pkg", "EULA.txt")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException(
            "Repository root not found above the test output.");
    }

    private static string ReadRepo(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { RepoRoot() }.Concat(parts).ToArray()));

    [Fact]
    public void Build_CleansStaleWpfTempProject()
    {
        var csproj = ReadRepo("ShouTech.ERP.csproj");
        // Cleanup before the build (stale leftover from a failed or
        // interrupted build) and after markup compilation / Build.
        Assert.Contains("CleanStaleWpfTempProjectBeforeBuild", csproj, StringComparison.Ordinal);
        Assert.Contains("BeforeTargets=\"PrepareForBuild\"", csproj, StringComparison.Ordinal);
        Assert.Contains("CleanWpfTempProjectAfterMarkup", csproj, StringComparison.Ordinal);
        Assert.Contains("AfterTargets=\"MarkupCompilePass1;Build\"", csproj, StringComparison.Ordinal);
        Assert.Contains("*_wpftmp.csproj", csproj, StringComparison.Ordinal);
        // Only the real project cleans up: the generated *_wpftmp
        // project is a copy of this file and must not delete itself.
        Assert.Contains(
            "Condition=\"'$(MSBuildProjectName)' == 'ShouTech.ERP'\"",
            csproj, StringComparison.Ordinal);
        // The temp project stays out of source control.
        Assert.Contains("*_wpftmp.csproj", ReadRepo(".gitignore"), StringComparison.Ordinal);
    }

    [Fact]
    public void RunCommands_PlainInRoot()
    {
        foreach (var doc in new[]
                 {
                     ReadRepo("README.md"),
                     ReadRepo("DEV.md"),
                     ReadRepo("docs", "SHOUTECH_ERP_EN.md"),
                 })
        {
            // Plain commands must work in the root (owner defect
            // 2026-12-17: a root .slnx beside the .csproj broke
            // plain `dotnet build` with MSB1011).
            Assert.Matches(new Regex(@"(?m)^dotnet build\s*$"), doc);
            Assert.Matches(new Regex(@"(?m)^dotnet run\s*$"), doc);
            Assert.DoesNotContain("build/ShouTech.sln", doc, StringComparison.Ordinal);
        }

        var ci = ReadRepo(".github", "workflows", "windows-ci.yml");
        // CI smoke-tests the default root `dotnet run` itself.
        Assert.Contains(
            "-ArgumentList 'run'", ci, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(RepoRoot(), "ShouTech.slnx")));
    }
}
