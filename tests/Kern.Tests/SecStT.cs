using System;
using System.IO;
using System.Linq;
using ShouTech.App.Services;
using ShouTech.Domain;
using Xunit;

namespace Kern.Tests;

/// <summary>Owner 2026-12-30: sensitive local state must not
/// appear to the customer. License/trial/device/install/check-in
/// state lives in opaque encrypted containers; legacy plaintext
/// is read once, rewritten encrypted, and deleted. No code path
/// writes a plaintext .json under Settings.</summary>
public sealed class SecStT
{
    [Fact]
    public void LegacyPlaintextMigratesToEncryptedAndIsDeleted()
    {
        var dir = Path.Combine(Path.GetTempPath(),
            "shoutech-secst-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var legacy = Path.Combine(dir, "license.local.json");
            var opaque = Path.Combine(dir, "lic.stc");
            File.WriteAllText(legacy, "{\"key\":\"secret\"}");
            Assert.Equal("{\"key\":\"secret\"}", SecSt.Read(opaque, legacy));
            Assert.False(File.Exists(legacy));
            Assert.True(File.Exists(opaque));
            Assert.DoesNotContain("secret",
                File.ReadAllText(opaque, System.Text.Encoding.Latin1));
            Assert.Equal("{\"key\":\"secret\"}", SecSt.Read(opaque, legacy));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void NoPlaintextJsonWrittenUnderSettings()
    {
        var root = FindRepoRoot();
        var forbidden = new[]
        {
            "\"license.local.json\"", "\"trial.json\"", "\"device.json\"",
            "\"verdict-cache.json\"", "\"checkin-state.json\"",
            "\"queue.json\"", "\"pos-settings.json\"",
        };
        foreach (var file in Directory.EnumerateFiles(
                     Path.Combine(root, "app"), "*.cs",
                     SearchOption.AllDirectories))
        {
            foreach (var line in File.ReadLines(file))
            {
                if (!line.Contains("WriteAllText", StringComparison.Ordinal)
                    && !line.Contains("WriteAllBytes", StringComparison.Ordinal))
                    continue;
                foreach (var name in forbidden)
                    Assert.False(line.Contains(name, StringComparison.Ordinal),
                        $"{file}: plaintext write of {name}");
            }
        }
        // Opaque names are the production defaults.
        var all = string.Join("\n", Directory.EnumerateFiles(
                Path.Combine(root, "app"), "*.cs", SearchOption.AllDirectories)
            .Select(File.ReadAllText));
        foreach (var name in new[]
                 { "lic.stc", "trl.stc", "dev.stc", "ins.stc", "seen.stc",
                   "iky.stc", "sgn.stc", "bky.stc", "coms.stci" })
            Assert.Contains(name, all);
    }

    [Fact]
    public void ToolsDecryptCompanyIndexThroughSharedContainer()
    {
        // The standalone tools read coms.stci through the same
        // StCont container the main program writes (XptCry
        // delegates to it), so the index is never plaintext and
        // never unreadable by the repair/support tools.
        var json = "{\"Companies\":[{\"Code\":\"001\"}]}";
        var container = XptCry.Encrypt(
            System.Text.Encoding.UTF8.GetBytes(json),
            XptCry.KindCompanyIndex);
        Assert.True(StCont.IsContainer(container));
        Assert.Equal(json, System.Text.Encoding.UTF8.GetString(
            StCont.Decrypt(container, StCont.KindCompanyIndex)));
        var paths = File.ReadAllText(Path.Combine(
            FindRepoRoot(), "tools", "StCore", "Paths.cs"));
        Assert.Contains("StCont.Decrypt(bytes, StCont.KindCompanyIndex)", paths);
        Assert.DoesNotContain("JsonDocument.Parse(File.ReadAllText(path))", paths);
    }


    [Fact]
    public void WritesOnlyToProgramDataAndLocal()
    {
        // Owner 2026-12-30 22:14: the program writes/exports only
        // to ProgramData and AppData\Local (or a path the user
        // explicitly picks in a save dialog). No Temp staging,
        // no Registry writes, Roaming is legacy-read/migration
        // source only in the allowlisted files.
        var root = FindRepoRoot();
        var roamingAllow = new[]
        {
            "Company.cs", "Backup.cs", "BcdDesWin.cs", "CshDrS.cs",
            "Trial.cs",
        };
        foreach (var file in Directory.EnumerateFiles(
                     Path.Combine(root, "app"), "*.cs",
                     SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            Assert.False(text.Contains("Path.GetTempPath()",
                    StringComparison.Ordinal),
                $"{file}: Temp staging write");
            Assert.False(text.Contains("CreateSubKey",
                    StringComparison.Ordinal),
                $"{file}: Registry write");
            if (text.Contains("SpecialFolder.ApplicationData",
                    StringComparison.Ordinal))
                Assert.Contains(Path.GetFileName(file), roamingAllow);
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null
               && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName
            ?? throw new InvalidOperationException("Repo root not found.");
    }
}
