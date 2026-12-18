using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using ShouTech.App.Configuration;
using Xunit;

namespace Kern.Tests;

/// <summary>Shipped-configuration truthfulness + third-party notices
/// (2026-12-10): version/identity unified, dead requirement /
/// telemetry / auto-update / local-LLM settings removed with no
/// consumers, no unverified external contact promised, notices
/// inventory covers the actual packages, and the repository-root
/// Apache LICENSE.txt stays out of the customer package.</summary>
public sealed class CfgNotTests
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
    public void VersionAndIdentity_Unified()
    {
        using var doc = JsonDocument.Parse(ReadRepo("cfg", "appset.json"));
        var app = doc.RootElement.GetProperty("Application");
        Assert.Equal("10.6.0", app.GetProperty("Version").GetString());
        Assert.Equal("ShouTech Software", app.GetProperty("Company").GetString());
        Assert.Equal("© 2026 ShouTech Software. All rights reserved.",
            app.GetProperty("Copyright").GetString());

        var csproj = ReadRepo("ShouTech.ERP.csproj");
        Assert.Contains("<Version>10.6.0</Version>", csproj, StringComparison.Ordinal);
        Assert.Contains("<Company>ShouTech Software</Company>", csproj, StringComparison.Ordinal);
        Assert.Contains("<Product>ShouTech ERP</Product>", csproj, StringComparison.Ordinal);
        Assert.Contains("<Copyright>© 2026 ShouTech Software. All rights reserved.</Copyright>",
            csproj, StringComparison.Ordinal);
        Assert.Contains("#define MyAppVersion \"10.6.0\"",
            ReadRepo("packaging", "ShouTech.iss"), StringComparison.Ordinal);
        Assert.Contains("ShouTech ERP 10.6.0",
            ReadRepo("packaging", "THIRD-PARTY-NOTICES.txt"), StringComparison.Ordinal);

        var defaults = new ApplicationSettings();
        Assert.Equal("10.6.0", defaults.Version);
        Assert.Equal("ShouTech Software", defaults.Company);
        Assert.Equal(app.GetProperty("Copyright").GetString(), defaults.Copyright);
    }

    [Fact]
    public void DeadSettings_RemovedAndNoExternalPromise()
    {
        var json = ReadRepo("cfg", "appset.json");
        foreach (var dead in new[]
                 {
                     "RequireDongle", "RequireLicense", "RequireOnlineActivation",
                     "EnableTelemetry", "TelemetryEndpoint", "EnableAutoUpdate",
                     "AutoUpdateCheckIntervalHours", "Ollama", "11434",
                     "telemetry.shoutech.com", "support@shoutech.com",
                     "www.shoutech.com", "\"0.6.0\""
                 })
            Assert.DoesNotContain(dead, json, StringComparison.Ordinal);

        // The settings classes carry no dead switches either; the
        // entitlement provider chain and the (empty) activation
        // server are the real gates.
        foreach (var type in new[]
                 {
                     typeof(ApplicationSettings), typeof(SecuritySettings),
                     typeof(ActivationSettings), typeof(AppSetng)
                 })
            foreach (var dead in new[]
                     {
                         "RequireDongle", "RequireLicense", "RequireOnlineActivation",
                         "EnableTelemetry", "TelemetryEndpoint", "EnableAutoUpdate",
                         "AutoUpdateCheckIntervalHours", "AI"
                     })
                Assert.Null(type.GetProperty(dead));

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var app = root.GetProperty("Application");
        Assert.Equal("", app.GetProperty("Website").GetString());
        Assert.Equal("", app.GetProperty("SupportEmail").GetString());
        Assert.False(root.GetProperty("OnlineServices")
            .GetProperty("Enabled").GetBoolean());
        Assert.Equal("", root.GetProperty("Licensing")
            .GetProperty("Activation").GetProperty("ActivationServer").GetString());
        Assert.False(root.TryGetProperty("AI", out _));

        Assert.Equal("Production", app.GetProperty("Environment").GetString());
        Assert.Equal("Production", app.GetProperty("EnvironmentType").GetString());

        var defaults = new ApplicationSettings();
        Assert.Equal("Production", defaults.Environment);
        Assert.Equal("Production", defaults.EnvironmentType);
        Assert.Equal("", defaults.Website);
        Assert.Equal("", defaults.SupportEmail);
        Assert.False(new OnlineServicesSettings().Enabled);
        Assert.Equal("", new ActivationSettings().ActivationServer);
    }

    [Fact]
    public void Notices_CoverActualPackagesAndShip()
    {
        var notices = ReadRepo("packaging", "THIRD-PARTY-NOTICES.txt");
        var csproj = ReadRepo("ShouTech.ERP.csproj");
        // Every direct package reference must be inventoried.
        foreach (Match m in Regex.Matches(csproj,
                     @"PackageReference Include=""([^""]+)"" Version=""([^""]+)"""))
            Assert.Contains($"{m.Groups[1].Value} {m.Groups[2].Value}",
                notices, StringComparison.Ordinal);
        foreach (var expected in new[]
                 {
                     "MIT License", "Apache License", "Version 2.0",
                     "PostgreSQL", "SQLite", "public domain",
                     "does not grant any rights in ShouTech ERP itself"
                 })
            Assert.Contains(expected, notices, StringComparison.Ordinal);
        // Shipped to output and publish (installer packages publish).
        Assert.Contains("packaging\\THIRD-PARTY-NOTICES.txt", csproj,
            StringComparison.Ordinal);
        Assert.Contains("CopyToPublishDirectory", csproj, StringComparison.Ordinal);
    }

    [Fact]
    public void RootLicense_NotInCustomerPackage()
    {
        // Root LICENSE.txt (Apache 2.0) is a repository file pending
        // an owner/lawyer scope decision; it must never ship as the
        // customer product license. Default items are off and no
        // packaging step copies it.
        var csproj = ReadRepo("ShouTech.ERP.csproj");
        Assert.Contains("<EnableDefaultNoneItems>false</EnableDefaultNoneItems>",
            csproj, StringComparison.Ordinal);
        Assert.DoesNotContain("LICENSE.txt", csproj, StringComparison.Ordinal);
        Assert.DoesNotContain("LICENSE.txt",
            ReadRepo("packaging", "ShouTech.iss"), StringComparison.Ordinal);
        Assert.DoesNotContain("LICENSE.txt",
            ReadRepo("packaging", "build-installer.ps1"), StringComparison.Ordinal);
    }

    [Fact]
    public void ShippedConfigAndNotices_NoComparedProgramNames()
    {
        var pattern = new Regex(
            @"Alameen|Al-Ameen|Phenix|Sahli|ERPNext|Odoo|QuickBooks|" +
            @"Dynamics|NetSuite|Zoho|Claude|Anthropic|Intuit",
            RegexOptions.IgnoreCase);
        foreach (var file in new[]
                 {
                     ReadRepo("cfg", "appset.json"),
                     ReadRepo("packaging", "THIRD-PARTY-NOTICES.txt"),
                     ReadRepo("packaging", "README.md")
                 })
            Assert.DoesNotMatch(pattern, file);
    }
}
