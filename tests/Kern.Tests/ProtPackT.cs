using System;
using System.IO;
using System.Linq;
using System.Text;
using ShouTech.Domain;
using Xunit;

namespace Kern.Tests;

/// <summary>Installed-file protection (docs/PROTECTION.md): the
/// encrypted resource pack round-trips, hides paths and content,
/// rejects tampering, and the packaging pipeline is wired so a sale
/// build cannot ship plaintext program data or unsigned code.</summary>
public sealed class ProtPackTests
{
    // Pack image produced by tools/ProtPack (writer is tool-only, so
    // the shipped reader is tested against a fixed vector):
    //   cfg/appset.json        {"Application":{"Environment":"Production"}}
    //   Resources/Lang/En.json {"App.Title":"ShouTech ERP"}
    private const string VectorBase64 =
        "U1RQSwECAAAAV01BNSvJ52VShaO4PwAAAFNXvDOFqchNf6ZPg0UpJXVUsz7UZ8VfH5znnbzT0Jd44BLf+8m9+v4ki8C423UgQoHzQKIaPm6yO5Vep3cTYJYKaJ+nU+/c71ok0lm5uyASMm47Kx0c5ryQwsM2AAAAgw216GU8xHTjd+MRWwhBQKNovJTMoVbf8NO3f4QvAQHtl1WDA3qjDqfrhJzgBMvhDEiGvUslhw/JduIi03Gw5uNNsPBSXg==";

    private static byte[] Vector() => Convert.FromBase64String(VectorBase64);

    [Fact]
    public void PackRoundTripsEntriesCaseInsensitively()
    {
        var pack = Vector();
        Assert.Equal(
            new[] { "cfg/appset.json", "Resources/Lang/En.json" },
            ProtPack.ParsePaths(pack).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray());
        Assert.Equal(
            "{\"Application\":{\"Environment\":\"Production\"}}",
            Encoding.UTF8.GetString(ProtPack.ReadFrom(pack, "CFG\\APPSET.JSON")));
        Assert.Equal(
            "{\"App.Title\":\"ShouTech ERP\"}",
            Encoding.UTF8.GetString(ProtPack.ReadFrom(pack, "Resources/Lang/En.json")));
    }

    [Fact]
    public void PackHidesPathsAndContent()
    {
        var image = Encoding.Latin1.GetString(Vector());
        Assert.DoesNotContain("appset", image, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Production", image, StringComparison.Ordinal);
        Assert.DoesNotContain("ShouTech ERP", image, StringComparison.Ordinal);
    }

    [Fact]
    public void TamperedPackFailsClosed()
    {
        var pack = Vector();
        pack[^5] ^= 0xFF;
        Assert.Throws<InvalidDataException>(() => ProtPack.ParsePaths(pack));

        var truncated = Vector()[..^10];
        Assert.Throws<InvalidDataException>(() => ProtPack.ParsePaths(truncated));

        Assert.Throws<InvalidDataException>(
            () => ProtPack.ReadFrom(Vector(), "cfg/missing.json"));
    }

    [Fact]
    public void PackagingPipelineProtectsAndGatesSaleBuilds()
    {
        var root = RepoRoot();
        var build = File.ReadAllText(Path.Combine(root, "packaging", "build-installer.ps1"));
        Assert.Contains("tools/ProtPack/ProtPack.csproj", build, StringComparison.Ordinal);
        Assert.Contains("pack $publishDir", build, StringComparison.Ordinal);
        Assert.Contains("SHOUTECH_OBFUSCATOR_CMD", build, StringComparison.Ordinal);
        Assert.Contains("Sale build requires -Sign", build, StringComparison.Ordinal);
        // Every first-party binary is signed, not only the exe.
        foreach (var binary in new[] { "ShouTech.ERP.exe", "ShouTech.ERP.dll", "Domain.dll", "App.dll", "Infra.dll" })
            Assert.Contains(binary, build, StringComparison.Ordinal);

        var installer = File.ReadAllText(Path.Combine(root, "packaging", "ShouTech.iss"));
        // Upgrades delete legacy plaintext so it cannot survive
        // beside the encrypted pack.
        Assert.Contains("[InstallDelete]", installer, StringComparison.Ordinal);
        Assert.Contains("{app}\\cfg\\appset.json", installer, StringComparison.Ordinal);
        Assert.Contains("{app}\\Resources\\Lang", installer, StringComparison.Ordinal);
        Assert.Contains("{app}\\dba", installer, StringComparison.Ordinal);
    }

    [Fact]
    public void BackupMutationsFailClosedWithoutPermissionService()
    {
        var root = RepoRoot();
        var backup = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "Backup.cs"));
        Assert.Contains("ISyncServ sync, IPermServ perm)", backup, StringComparison.Ordinal);
        Assert.Contains("if (_perm is null || !_perm.Has(PermCat.Backup.Create))", backup, StringComparison.Ordinal);
        Assert.Contains("if (_perm is null || !_perm.Has(PermCat.Backup.Restore))", backup, StringComparison.Ordinal);
    }

    [Fact]
    public void PasswordHashingUsesVersionedHighWorkFactorPbkdf2()
    {
        var root = RepoRoot();
        var auth = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "Auth.cs"));
        Assert.Contains("PBKDF2-SHA512", auth, StringComparison.Ordinal);
        Assert.Contains("DefaultIterations = 600_000", auth, StringComparison.Ordinal);
        Assert.Contains("MaximumAcceptedIterations = 2_000_000", auth, StringComparison.Ordinal);
    }

    [Fact]
    public void LoadersConsultThePack()
    {
        var root = RepoRoot();
        foreach (var (file, marker) in new[]
                 {
                     ("app/AppConfig.cs", "ProtPack.ReadText(\"cfg/appset.json\""),
                     ("app/SvcApp/Localization.cs", "ProtPack.ReadText($\"Resources/Lang/{fileName}\""),
                     ("app/SvcApp/ErrorCatalog.cs", "ProtPack.ReadText($\"Resources/Errors/{fileName}\""),
                     ("app/SvcApp/ShcTemp.cs", "ProtPack.List(\"Resources/COA\""),
                     ("app/Views/HelpWin.cs", "ProtPack.ReadText(\"docs/USER_GUIDE_EN.md\")"),
                     ("src/Infra/MigBdR.cs", "ProtPack.List($\"dba/mig/{provider}\""),
                     ("src/Infra/MigBdR.cs", "ProtPack.ReadText(\"dba/mig/checksums.json\"")
                 })
        {
            var text = File.ReadAllText(Path.Combine(root, file.Replace('/', Path.DirectorySeparatorChar)));
            Assert.Contains(marker, text, StringComparison.Ordinal);
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "packaging", "build-installer.ps1")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException(
            "Repository root (packaging/build-installer.ps1) not found above the test output.");
    }
}
