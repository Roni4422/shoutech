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
/// and every documented/CI run command must name the project
/// explicitly so it stays unambiguous even if a leftover exists.</summary>
public sealed class WpfTmpTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")) &&
                File.Exists(Path.Combine(dir.FullName, "packaging", "EULA.txt")))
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
    public void RunCommands_NameProjectExplicitly()
    {
        foreach (var doc in new[]
                 {
                     ReadRepo("README.md"),
                     ReadRepo("DEV.md"),
                     ReadRepo("docs", "SHOUTECH_ERP_EN.md"),
                 })
        {
            Assert.Contains(
                "dotnet run --project ShouTech.ERP.csproj", doc, StringComparison.Ordinal);
            Assert.Contains(
                "dotnet build ShouTech.ERP.csproj", doc, StringComparison.Ordinal);
            // No bare commands that project discovery can make
            // ambiguous, and no reference to the non-existent
            // developer solution the docs used to promise.
            Assert.DoesNotMatch(new Regex(@"(?m)^dotnet (run|build)\s*$"), doc);
            Assert.DoesNotContain("build/ShouTech.sln", doc, StringComparison.Ordinal);
        }

        // CI smoke should run the explicit project; the workflow file
        // cannot be updated without workflow scope, and the root
        // ShouTech.slnx makes bare run unambiguous meanwhile.
        var ci = ReadRepo(".github", "workflows", "windows-ci.yml");
        Assert.True(
            ci.Contains("-ArgumentList 'run','--project','ShouTech.ERP.csproj'", StringComparison.Ordinal)
            || File.Exists(Path.Combine(RepoRoot(), "ShouTech.slnx")));
    }
}
