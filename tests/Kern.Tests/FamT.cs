using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace Kern.Tests;

/// <summary>Window-family uniformity guards (docs/FAMILY_CONSISTENCY.md):
/// report windows inherit the family Silver tint from RptBase with no
/// per-report override, and the voucher entry windows declare their
/// essential purpose verbs so overflow never buries them.</summary>
public sealed class FamT
{
    [Fact]
    public void ReportWindowsDoNotOverrideFamilyTint()
    {
        var root = FindRepoRoot();
        var offenders = new List<string>();
        foreach (var file in Directory.GetFiles(
                     Path.Combine(root, "app", "Views"), "*.cs", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(file) == "RptBase.cs") continue;
            var text = File.ReadAllText(file);
            // Class blocks: from each class declaration to the next one.
            var classes = Regex.Matches(text,
                @"class\s+(\w+)\s*:\s*([^{]+)\{");
            for (var i = 0; i < classes.Count; i++)
            {
                var bases = classes[i].Groups[2].Value;
                if (!Regex.IsMatch(bases, @"\bRptBase\b")) continue;
                var start = classes[i].Index;
                var end = i + 1 < classes.Count ? classes[i + 1].Index : text.Length;
                var block = text.Substring(start, end - start);
                if (block.Contains("ScheduleTintName"))
                    offenders.Add($"{Path.GetFileName(file)}:{classes[i].Groups[1].Value}");
            }
        }
        Assert.True(offenders.Count == 0,
            "RptBase subclasses overriding the family tint: " + string.Join(", ", offenders));
    }

    [Fact]
    public void VoucherWindowsDeclareEssentialActions()
    {
        var root = FindRepoRoot();
        foreach (var file in new[] { "JrnWin.cs", "CshWin.cs", "ChqWin.cs" })
        {
            var text = File.ReadAllText(Path.Combine(root, "app", "Views", file));
            Assert.Contains("EssentialActionKeys", text);
            Assert.Contains("\"Common.New\"", text);
            Assert.Contains("\"Common.Save\"", text);
            Assert.Contains("\"Invoice.Print\"", text);
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
