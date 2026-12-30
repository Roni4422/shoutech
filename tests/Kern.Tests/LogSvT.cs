using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

public class LogServTests
{
    [Fact]
    public void ResolveLogDirectory_UsesLocalData_NeverAppFolder()
    {
        var root = CreateTempDirectory();
        try
        {
            var appBase = Directory.CreateDirectory(Path.Combine(root, "app")).FullName;
            var localAppData = Directory.CreateDirectory(Path.Combine(root, "local")).FullName;

            var resolved = LogServ.ResolveLogDirectory(appBase, localAppData);

            Assert.Equal(Path.Combine(localAppData, "ShouTech", "Data"), resolved);
            Assert.False(Directory.Exists(Path.Combine(appBase, "log")));
            Assert.True(Directory.Exists(resolved));
            Assert.Empty(Directory.EnumerateFiles(resolved, ".shoutech-write-probe-*.tmp"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ResolveLogDirectory_UsesLocalData_InDevLayout()
    {
        var root = CreateTempDirectory();
        try
        {
            var appRoot = Directory.CreateDirectory(Path.Combine(root, "ShouTech")).FullName;
            File.WriteAllText(Path.Combine(appRoot, "App.xaml"), "<Application />");
            var appBase = Directory.CreateDirectory(
                Path.Combine(appRoot, "bin", "Debug", "net10.0-windows")).FullName;
            var localAppData = Directory.CreateDirectory(Path.Combine(root, "local")).FullName;

            var resolved = LogServ.ResolveLogDirectory(appBase, localAppData);

            Assert.Equal(Path.Combine(localAppData, "ShouTech", "Data"), resolved);
            Assert.False(Directory.Exists(Path.Combine(appRoot, "log")));
            Assert.True(Directory.Exists(resolved));
            Assert.False(Directory.Exists(Path.Combine(appBase, "log")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ResolveLogDirectory_UsesLocalData_InPublishedLayout()
    {
        var root = CreateTempDirectory();
        try
        {
            var installDir = Directory.CreateDirectory(Path.Combine(root, "Program Files", "ShouTech")).FullName;
            var localAppData = Directory.CreateDirectory(Path.Combine(root, "local")).FullName;

            var resolved = LogServ.ResolveLogDirectory(installDir, localAppData);

            Assert.Equal(Path.Combine(localAppData, "ShouTech", "Data"), resolved);
            Assert.False(Directory.Exists(Path.Combine(installDir, "log")));
            Assert.True(Directory.Exists(resolved));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ResolveLogDirectory_FallsBackToLocalAppData_WhenAppLogPathIsBlocked()
    {
        var root = CreateTempDirectory();
        try
        {
            var appBase = Directory.CreateDirectory(Path.Combine(root, "app")).FullName;
            var localAppData = Directory.CreateDirectory(Path.Combine(root, "local")).FullName;
            File.WriteAllText(Path.Combine(appBase, "log"), "blocks directory creation");

            var resolved = LogServ.ResolveLogDirectory(appBase, localAppData);

            // Owner layout: only Data and Backups under ShouTech,
            // so fallback logs sit in the Data root, no log folder.
            Assert.Equal(Path.Combine(localAppData, "ShouTech", "Data"), resolved);
            Assert.False(Directory.Exists(Path.Combine(localAppData, "ShouTech", "log")));
            Assert.True(Directory.Exists(resolved));
            Assert.Empty(Directory.EnumerateFiles(resolved, ".shoutech-write-probe-*.tmp"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void LogFileNames_OnlyLogLogReadable_OthersOpaqueEncrypted()
    {
        Assert.Equal("log.log", LogServ.OperationalLogFileName);
        Assert.Equal("e.stc", LogServ.ErrorsLogFileName);
        Assert.Equal("n.stc", LogServ.ErrorIndexFileName);

        var log = new LogServ();
        Assert.Equal(LogServ.ResolveLogDirectory(), log.LogDirectory);
        Assert.Equal(Path.Combine(log.LogDirectory, "log.log"), log.LogFilePath);
        Assert.Equal(Path.Combine(log.LogDirectory, "e.stc"), log.ErrorsLogFilePath);
        Assert.True(File.Exists(log.LogFilePath));
        Assert.True(File.Exists(log.ErrorsLogFilePath));
        Assert.True(File.Exists(Path.Combine(log.LogDirectory, "n.stc")));
        Assert.False(File.Exists(Path.Combine(log.LogDirectory, "errors.log")));
        Assert.False(File.Exists(Path.Combine(log.LogDirectory, "error-index.json")));
        Assert.False(Directory.EnumerateFiles(log.LogDirectory, ".shoutech-write-probe-*.tmp").Any());
    }

    [Fact]
    public void ErrorIndex_ContainsCompleteErrorCatalog()
    {
        var log = new LogServ();
        var indexPath = Path.Combine(log.LogDirectory, "n.stc");
        var json = SecSt.Read(indexPath) ?? string.Empty;
        Assert.NotEqual("{}", json.Trim());

        using var document = JsonDocument.Parse(json);
        Assert.True(document.RootElement.TryGetProperty("Catalog", out var catalog));
        var indexedCodes = catalog.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.NotEmpty(indexedCodes);

        // Code-complete against the shipped English catalog.
        var englishPath = FindCatalogFile("En.json");
        using var english = JsonDocument.Parse(File.ReadAllText(englishPath));
        var catalogCodes = english.RootElement.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Equal(catalogCodes, indexedCodes);

        // The codes from Man's 2026-12-02 log carry their catalog names.
        Assert.Equal("PermissionLoadFailed",
            catalog.GetProperty("AUTH-2006").GetProperty("Name").GetString());
        Assert.Equal("DatabaseQueryFailed",
            catalog.GetProperty("DB-1005").GetProperty("Name").GetString());
        Assert.True(catalog.GetProperty("AUTH-2006").GetProperty("Messages").TryGetProperty("ar", out _));
    }

    private static string FindCatalogFile(string fileName)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            foreach (var candidate in new[]
            {
                Path.Combine(directory.FullName, "app", "Resources", "Errors", fileName),
                Path.Combine(directory.FullName, "Resources", "Errors", fileName)
            })
            {
                if (File.Exists(candidate))
                    return candidate;
            }
            directory = directory.Parent;
        }
        throw new FileNotFoundException("Error catalog file not found: " + fileName);
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            "shoutech-logserv-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
