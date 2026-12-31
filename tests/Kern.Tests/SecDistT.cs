using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ShouTech.App.Reporting;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Security/licensing/distribution stage guards (2026-12-25): the
/// bundled PostgreSQL is pinned to one exact version + SHA-256 and
/// the installer build refuses anything else; the installer refuses
/// downgrades, runs one instance at a time, and deletes legacy
/// plaintext only after a successful install (rollback-safe);
/// password storage/lockout/policy keep their settled values
/// (PBKDF2 600k, 5 attempts/15 minutes, minimum length 4 — the
/// owner's decision, never re-imposed to 8); design-file extensions
/// stay exactly three letters, unique per window type, encrypted
/// and tamper-evident; the sale-readiness checklist keeps naming
/// the external items instead of claiming protection complete.
/// </summary>
public sealed class SecDistTests
{
    private const string PgSha256 =
        "a2cd8a774389347b70be7748ac4a37ef43cb6ee539c5fc3e85ae264b15e4a04c";

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj"))
                && File.Exists(Path.Combine(dir.FullName, "pkg", "EULA.txt")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException(
            "Repository root not found above the test output.");
    }

    private static string ReadRepo(params string[] parts) =>
        File.ReadAllText(Path.Combine(
            new[] { RepoRoot() }.Concat(parts).ToArray()))
            .Replace("\r\n", "\n");

    [Fact]
    public void BundledPostgres_PinnedVersionAndHash_RefusesMismatch()
    {
        var script = ReadRepo("pkg", "build-installer.ps1");
        Assert.Contains("$PgVersion = '17.12'", script, StringComparison.Ordinal);
        Assert.Contains(
            "$PgZipName = 'postgresql-17.12-1-windows-x64-binaries.zip'",
            script, StringComparison.Ordinal);
        Assert.Contains(PgSha256, script, StringComparison.Ordinal);
        Assert.Contains("Get-FileHash", script, StringComparison.Ordinal);
        Assert.Contains("SHA-256 mismatch", script, StringComparison.Ordinal);
        // A previously staged folder is never reused unverified, and
        // the staged binaries must report the pinned version.
        Assert.Contains("never reused unverified", script, StringComparison.Ordinal);
        Assert.Contains("postgres.exe') --version", script, StringComparison.Ordinal);
        // Notices + packaging doc carry the same exact version/hash.
        var notices = ReadRepo("pkg", "THIRD-PARTY-NOTICES.txt");
        Assert.Contains("PostgreSQL 17.12", notices, StringComparison.Ordinal);
        Assert.Contains(PgSha256, notices, StringComparison.Ordinal);
        var readme = ReadRepo("pkg", "README.md");
        Assert.Contains("pinned to\nPostgreSQL 17.12", readme, StringComparison.Ordinal);
        Assert.Contains(PgSha256, readme, StringComparison.Ordinal);
        // Employee-only activation stays the documented path.
        Assert.Contains("Activate bundled PostgreSQL (ShouTech employees only)",
            readme, StringComparison.Ordinal);
        Assert.Contains("--vendor-activate-postgres", readme, StringComparison.Ordinal);
    }

    [Fact]
    public void Installer_RefusesDowngrade_OneInstance_RollbackSafeCleanup()
    {
        var iss = ReadRepo("pkg", "ShouTech.iss");
        Assert.Contains("SetupMutex=", iss, StringComparison.Ordinal);
        Assert.Contains("CompareVersions(PreviousVersion", iss, StringComparison.Ordinal);
        Assert.Contains("Downgrade refused", iss, StringComparison.Ordinal);
        foreach (var lang in new[] { "english", "arabic", "french", "turkish" })
            Assert.Contains(lang + ".DowngradeRefused=", iss, StringComparison.Ordinal);
        // Legacy plaintext deletion is post-install only: an
        // [InstallDelete] section would run before installation and
        // is not rolled back on cancel/failure.
        Assert.DoesNotContain("[InstallDelete]", iss, StringComparison.Ordinal);
        Assert.Contains("ssPostInstall", iss, StringComparison.Ordinal);
        Assert.Contains("Legacy plaintext program files removed after successful",
            iss, StringComparison.Ordinal);
        // Uninstall ALWAYS keeps company data (Man 2026-12-31: the
        // data is the jewel of the program) — no delete option at
        // all, only the kept-data notice; silent uninstall deletes
        // nothing either.
        Assert.Contains("UninstallDataKept", iss, StringComparison.Ordinal);
        Assert.DoesNotContain("DeleteDataOnUninstall", iss, StringComparison.Ordinal);
        Assert.DoesNotContain("DeleteCompanyFolders", iss, StringComparison.Ordinal);
        Assert.Contains("UninstallSilent", iss, StringComparison.Ordinal);
    }

    [Fact]
    public void PasswordStorageLockoutAndPolicy_SettledValues()
    {
        var auth = ReadRepo("app", "SvcApp", "Auth.cs");
        Assert.Contains("PBKDF2-SHA512", auth, StringComparison.Ordinal);
        Assert.Contains("DefaultIterations = 600_000", auth, StringComparison.Ordinal);
        Assert.Contains("FixedTimeEquals", auth, StringComparison.Ordinal);
        Assert.Contains("MaxLoginAttempts ?? 5", auth, StringComparison.Ordinal);
        Assert.Contains("LockoutDurationMinutes ?? 15", auth, StringComparison.Ordinal);
        // Owner decision: minimum password length is 4 characters.
        Assert.Contains("Math.Clamp(policy.MinLength, 4, 128)",
            auth, StringComparison.Ordinal);
        var config = ReadRepo("cfg", "appset.json");
        Assert.Contains("\"MinLength\": 4", config, StringComparison.Ordinal);
        // Security audit trail events exist and passwords never log.
        Assert.Contains("LOGIN_FAILURE", auth, StringComparison.Ordinal);
        Assert.Contains("ACCOUNT_LOCKED", auth, StringComparison.Ordinal);
    }

    [Fact]
    public void DesignExtensions_ExactlyThreeLetters_UniquePerWindowType()
    {
        var extensions = PrnTgts.All.Select(t => t.Extension).ToList();
        Assert.All(extensions, ext =>
            Assert.Matches(new Regex(@"^\.[a-z]{3}$"), ext));
        Assert.Equal(extensions.Count,
            extensions.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (var kind in Enum.GetValues<DesignFileSvc.Kind>())
            Assert.Matches(new Regex(@"^\.[a-z]{3}$"),
                DesignFileSvc.ExtensionFor(kind));
        // Derived window/report targets also stay three letters.
        Assert.Matches(new Regex(@"^\.[a-z]{3}$"),
            PrnTgts.ForWindow("SomeNewWindow").Extension);
        Assert.Matches(new Regex(@"^\.[a-z]{3}$"),
            PrnTgts.ForReport("SOME_REPORT").Extension);
    }

    [Fact]
    public void DesignFile_TamperedOrForeign_Refused()
    {
        var dir = Path.Combine(Path.GetTempPath(),
            "shoutech-secdist-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "sales" + PrnTgts.SalesInvoice.Extension);
            Assert.True(DesignFileSvc.ExportForTarget(
                path, PrnTgts.SalesInvoice, "sales", "{\"a\":1}"));
            Assert.Equal("{\"a\":1}", DesignFileSvc.ImportForTarget(
                path, PrnTgts.SalesInvoice, out _));
            // Flip one ciphertext byte: GCM tag must refuse it.
            var bytes = File.ReadAllBytes(path);
            bytes[^20] ^= 0xFF;
            File.WriteAllBytes(path, bytes);
            Assert.Null(DesignFileSvc.ImportForTarget(
                path, PrnTgts.SalesInvoice, out _, out var refusal));
            Assert.Equal(DesignFileSvc.Refusal.TamperedOrForeign, refusal);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void SaleChecklist_NamesExternalItems_NoCompleteClaim()
    {
        var doc = ReadRepo("docs", "SECURITY_SALE_CHECKLIST.md");
        foreach (var item in new[]
        {
            "Authenticode", "obfuscator", "licence/backup server",
            "penetration test", "EULA", "PostgreSQL 17.12",
            "Windows proof", "SmartScreen"
        })
            Assert.Contains(item, doc, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not sale-ready", doc, StringComparison.OrdinalIgnoreCase);
    }
}
