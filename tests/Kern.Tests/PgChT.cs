using System;
﻿using System.IO;
using System.Linq;
using System.Text.Json;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using ShouTech.Domain;
using Xunit;

namespace Kern.Tests;

// Setup-wizard database choice (owner reports 2026-12-02): SQLite is
// the default; a PostgreSQL choice must persist on the company record
// with its connection fields and bundled flag, and the password must
// never appear in the record in plaintext. The bundled password is
// set only by ShouTech employees, and the per-user folder holds
// exactly two folders: Data and Backups (owner 2026-12-30).
public class PgChoiceTests
{
    [Theory]
    [InlineData("integer", "boolean", true)]
    [InlineData("text", "uuid", true)]
    [InlineData("text", "temporal", true)]
    [InlineData("text", "integer", true)]
    [InlineData("text", "json", true)]
    [InlineData("real", "numeric", true)]
    [InlineData("text", "boolean", false)]
    [InlineData("blob", "json", false)]
    [InlineData("uuid", "text", false)]
    public void DatabaseConversion_TypeFamilyCompatibilityIsExplicit(
        string source, string target, bool expected)
        => Assert.Equal(expected,
            ShouTech.Infrastructure.DbConv.IsSupportedTypeConversion(source, target));

    [Fact]
    public void PostgresRecord_CarriesProviderAndConnectionFields()
    {
        var record = new StoredCoRec
        {
            Code = "001",
            DatabaseProvider = "PostgreSQL",
            DbPath = "shoutech001",
            PgHost = "db.example.local",
            PgPort = 5433,
            PgDatabase = "shoutech001",
            PgUsername = "shoutech",
            PgBundled = false
        };

        var cs = PgConn.BuildRecordConnectionString(record);

        Assert.NotNull(cs);
        Assert.Contains("db.example.local", cs);
        Assert.Contains("5433", cs);
        Assert.Contains("shoutech001", cs);
        Assert.Contains("shoutech", cs);
        Assert.DoesNotContain("Password", cs);
    }

    [Fact]
    public void CompanyCreation_SqliteRequiresAndUsesItsOwnFile()
    {
        var path = Path.Combine(Path.GetTempPath(), "shoutech-isolation", "company.db");
        var request = new NewCoReq { DatabaseProvider = "SQLite", DbPath = path };

        var connection = CoCreateSvc.ResolveCreateConnectionString(request, "sqlite");

        Assert.Contains(Path.GetFullPath(path), connection, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Foreign Keys=True", connection, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Host=", connection, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CompanyCreation_SqliteRejectsPostgreSqlConnection()
    {
        var request = new NewCoReq
        {
            DatabaseProvider = "SQLite",
            DbPath = "Host=db.example.local;Database=company;Username=shoutech"
        };

        var error = Assert.Throws<AppError>(
            () => CoCreateSvc.ResolveCreateConnectionString(request, "sqlite"));
        Assert.Equal(ErrorCodes.CompanyDatabasePathMissing, error.Code);
    }

    [Fact]
    public void CompanyCreation_PostgreSqlRequiresItsOwnServerSettings()
    {
        var request = new NewCoReq
        {
            DatabaseProvider = "PostgreSQL",
            DbPath = "C:\\Company\\company.db"
        };

        var error = Assert.Throws<AppError>(
            () => CoCreateSvc.ResolveCreateConnectionString(request, "postgresql"));
        Assert.Equal(ErrorCodes.PostgresSettingsRequired, error.Code);
    }

    [Fact]
    public void CompanyCreation_PostgreSqlRejectsSqliteConnection()
    {
        var request = new NewCoReq
        {
            DatabaseProvider = "PostgreSQL",
            DbPath = "Data Source=C:\\Company\\company.db"
        };

        var error = Assert.Throws<AppError>(
            () => CoCreateSvc.ResolveCreateConnectionString(request, "postgresql"));
        Assert.Equal(ErrorCodes.PostgresSettingsRequired, error.Code);
    }

    [Fact]
    public void CompanyCreation_PostgreSqlUsesOnlyExplicitConnection()
    {
        var request = new NewCoReq
        {
            DatabaseProvider = "PostgreSQL",
            PgHost = "db.example.local",
            PgPort = 5433,
            PgDatabase = "company_001",
            PgUsername = "shoutech",
            PgPassword = "not-logged"
        };

        var connection = CoCreateSvc.ResolveCreateConnectionString(request, "postgresql");

        Assert.Contains("Host=db.example.local", connection, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Database=company_001", connection, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Username=shoutech", connection, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Password=not-logged", connection, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CompanyCreation_UnknownProviderIsRejected()
    {
        var request = new NewCoReq { DatabaseProvider = "MySQL", DbPath = "company.db" };

        Assert.Throws<NotSupportedException>(
            () => CoCreateSvc.ResolveCreateConnectionString(request, "MySQL"));
    }

    [Fact]
    public void RestoreTarget_AcceptsMatchingProviderAndCompany()
    {
        var manifest = new SteiManifest
        {
            DataScope = "CompanyData",
            SourceDatabaseProvider = "sqlite",
            SourceCompanyCode = "001"
        };

        SteiSvc.ValidateRestoreTarget(manifest, "SQLite", "001");
    }

    [Fact]
    public void RestoreTarget_RejectsDifferentProvider()
    {
        var manifest = new SteiManifest
        {
            DataScope = "CompanyData",
            SourceDatabaseProvider = "sqlite",
            SourceCompanyCode = "001"
        };

        Assert.Throws<InvalidDataException>(
            () => SteiSvc.ValidateRestoreTarget(manifest, "PostgreSQL", "001"));
    }

    [Fact]
    public void RestoreTarget_RejectsDifferentCompany()
    {
        var manifest = new SteiManifest
        {
            DataScope = "CompanyData",
            SourceDatabaseProvider = "postgresql",
            SourceCompanyCode = "001"
        };

        Assert.Throws<InvalidDataException>(
            () => SteiSvc.ValidateRestoreTarget(manifest, "PostgreSQL", "002"));
    }

    [Fact]
    public void RestoreTarget_RejectsLegacyUnidentifiedProvider()
    {
        var manifest = new SteiManifest
        {
            DataScope = "CompanyData",
            SourceCompanyCode = "001"
        };

        Assert.Throws<InvalidDataException>(
            () => SteiSvc.ValidateRestoreTarget(manifest, "SQLite", "001"));
    }

    [Fact]
    public void BundledRecord_DistinguishesBundledFromExternal()
    {
        var bundled = new StoredCoRec
        {
            DatabaseProvider = "PostgreSQL",
            PgHost = PgBundle.Host,
            PgPort = PgBundle.Port,
            PgDatabase = "shoutech002",
            PgUsername = PgBundle.Superuser,
            PgBundled = true
        };

        Assert.True(bundled.PgBundled);
        Assert.NotNull(PgConn.BuildRecordConnectionString(bundled));
    }

    [Fact]
    public void RecordJson_NeverContainsPlaintextPassword()
    {
        var record = new StoredCoRec
        {
            DatabaseProvider = "PostgreSQL",
            PgDatabase = "shoutech003",
            PgPasswordProtected = "protected-blob"
        };

        var json = JsonSerializer.Serialize(record);

        Assert.Contains("protected-blob", json);
        Assert.DoesNotContain("\"PgPassword\":", json);
    }

    [Theory]
    [InlineData("shoutech001", true)]
    [InlineData("ShouTech_2", true)]
    [InlineData("", false)]
    [InlineData("bad name", false)]
    [InlineData("bad;name", false)]
    [InlineData("bad\"name", false)]
    public void DatabaseNameValidation(string name, bool expected)
        => Assert.Equal(expected, PgConn.IsValidDatabaseName(name));

    // Owner rule 2026-12-02: the bundled PostgreSQL password is set
    // only by ShouTech employees. First initialization without a
    // vendor-set password is refused; a customer-supplied password
    // never initializes the cluster.
    [Fact]
    public void BundledStart_VendorPasswordWins()
        => Assert.Equal("vendor-set",
            PgBundle.ResolveStartPassword(false, "vendor-set", "record-pw"));

    [Fact]
    public void BundledStart_InitializedClusterMayUseRecordPassword()
        => Assert.Equal("record-pw",
            PgBundle.ResolveStartPassword(true, null, "record-pw"));

    [Fact]
    public void BundledStart_FirstInitWithoutVendorPassword_Refused()
    {
        var ex = Assert.Throws<AppError>(
            () => PgBundle.ResolveStartPassword(false, null, "customer-pw"));
        Assert.Equal(ErrorCodes.PostgresVendorActivationRequired, ex.Code);
    }

    [Fact]
    public void BundledStart_NoPasswordAtAll_Refused()
    {
        var ex = Assert.Throws<AppError>(
            () => PgBundle.ResolveStartPassword(true, null, null));
        Assert.Equal(ErrorCodes.PostgresVendorActivationRequired, ex.Code);
    }

    [Fact]
    public void SetVendorPassword_RejectsEmpty()
    {
        var ex = Assert.Throws<AppError>(() => PgBundle.SetVendorPassword(""));
        Assert.Equal(ErrorCodes.PostgresSettingsRequired, ex.Code);
    }

    [Fact]
    public void VendorPasswordStore_LivesInSettingsFolder()
        => Assert.Equal(
            Path.Combine(AppPaths.Data, "pgp.stc"),
            PgBundle.VendorPasswordPath);

    // Safe place: the Database folder under the per-user app root
    // is the protected place; paths outside the root are left alone.
    [Fact]
    public void SafeDir_RecognizesManagedPaths()
    {
        Assert.True(SafeDir.IsUnderAppRoot(AppPaths.Database));
        Assert.True(SafeDir.IsUnderAppRoot(PgBundle.DataDirectory));
        Assert.True(SafeDir.IsProtectedPath(AppPaths.Database));
        Assert.True(SafeDir.IsProtectedPath(AppPaths.Settings)); // Settings alias = Data
        Assert.False(SafeDir.IsUnderAppRoot(Path.GetTempPath()));
        Assert.False(SafeDir.IsUnderAppRoot(""));
        Assert.False(SafeDir.IsUnderAppRoot(null));
    }

    // Owner layout 2026-12-30 20:57: ShouTech holds ONLY Data
    // and Backups; inside Data one folder per company named by
    // the company name with <CompanyName>.db inside, opaque
    // containers as files in the Data root, nothing else.
    [Fact]
    public void AppPaths_OnlyDataAndBackupsUnderRoot()
    {
        Assert.Equal("ShouTech", Path.GetFileName(AppPaths.Root));
        Assert.Equal(Path.Combine(AppPaths.Root, "Data"), AppPaths.Data);
        Assert.Equal(Path.Combine(AppPaths.Root, "Backups"), AppPaths.Backups);
        Assert.Equal(AppPaths.Data, AppPaths.Settings);
        Assert.Equal(AppPaths.Data, AppPaths.Database);
        Assert.Equal(AppPaths.Data, AppPaths.Security);
        Assert.Equal(AppPaths.Data, AppPaths.Cfg);
        Assert.Equal(AppPaths.Data, AppPaths.Sync);
        Assert.Equal(
            Path.Combine(AppPaths.Data, "Acme Trading", "Acme Trading.db"),
            AppPaths.CompanyDbPath("Acme Trading", "001"));
        // Same company name twice: code suffix on folder and file.
        Assert.Equal(
            Path.Combine(AppPaths.Data, "Acme Trading (002)", "Acme Trading (002).db"),
            AppPaths.CompanyDbPath("Acme Trading", "002",
                new[] { "Acme Trading" }));
        // Invalid characters collapse; reserved/empty fall back.
        Assert.Equal("A B", AppPaths.CompanyFolderName("A/B", "001"));
        Assert.Equal("CON (001)", AppPaths.CompanyFolderName("CON", "001"));
        Assert.Equal("001", AppPaths.CompanyFolderName("  ", "001"));
    }

    [Fact]
    public void LayoutMig_MovesErpTree_IntoDataAndBackupsOnly()
    {
        var roots = NewTempRoots();
        try
        {
            var root = roots.Root;
            var erp = Path.Combine(root, "ERP");
            Write(Path.Combine(erp, "Settings", "lic.stc"), "lic");
            Write(Path.Combine(erp, "Settings", "kys", "abc.stc"), "key");
            Write(Path.Combine(erp, "Settings", "msc", "smtp.protected"), "secret");
            Write(Path.Combine(erp, "Settings", "eiv", "cert.pfx.protected"), "cert");
            Write(Path.Combine(erp, "Database", "system.db"), "sys");
            Write(Path.Combine(erp, "Database", "ShouTech001.db"), "db");
            Write(Path.Combine(erp, "Database", "pgsql-data", "PG_VERSION"), "16");
            Write(Path.Combine(erp, "Backups", "001", "backup.zip"), "backup");
            Write(Path.Combine(root, "userprefs.json"), "prefs");
            Write(Path.Combine(root, "cfg", "device.json"), "device");
            var index = new StoredCoFile
            {
                Companies = new System.Collections.Generic.List<StoredCoRec>
                {
                    new()
                    {
                        Code = "001", Name = "Acme Trading",
                        DatabaseProvider = "SQLite",
                        DbPath = Path.Combine(erp, "Database", "ShouTech001.db"),
                    },
                    new()
                    {
                        Code = "002", Name = "Acme Trading",
                        DatabaseProvider = "SQLite",
                        DbPath = Path.Combine(erp, "Database", "ShouTech002.db"),
                    },
                }
            };
            Write(Path.Combine(erp, "Database", "ShouTech002.db"), "db2");
            Directory.CreateDirectory(Path.Combine(erp, "Database"));
            File.WriteAllBytes(Path.Combine(erp, "Database", "coms.stci"),
                CoLocalStore.EncryptIndex(index));

            LayoutMig.Run(roots);

            var data = Path.Combine(root, "Data");
            Assert.Equal("db", Read(Path.Combine(
                data, "Acme Trading", "Acme Trading.db")));
            Assert.Equal("db2", Read(Path.Combine(
                data, "Acme Trading (002)", "Acme Trading (002).db")));
            Assert.Equal("lic", Read(Path.Combine(data, "lic.stc")));
            Assert.Equal("key", Read(Path.Combine(data, "abc.stc")));
            Assert.Equal("secret", Read(Path.Combine(data, "msc-smtp.protected")));
            Assert.Equal("cert", Read(Path.Combine(data, "eiv-cert.pfx.protected")));
            Assert.Equal("sys", Read(Path.Combine(data, "system.db")));
            Assert.Equal("prefs", Read(Path.Combine(data, "userprefs.json")));
            Assert.Equal("device", Read(Path.Combine(data, "device.json")));
            Assert.Equal("backup", Read(Path.Combine(
                root, "Backups", "001", "backup.zip")));
            Assert.True(File.Exists(Path.Combine(data, "coms.stci")));
            var moved = CoLocalStore.ReadIndexFile(
                Path.Combine(data, "coms.stci")).Companies;
            Assert.Equal(Path.Combine(data, "Acme Trading", "Acme Trading.db"),
                moved[0].DbPath);
            Assert.False(Directory.Exists(erp));
            var folders = Directory.GetDirectories(root)
                .Select(Path.GetFileName)
                .OrderBy(n => n, System.StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(new[] { "Backups", "Data" }, folders);
        }
        finally
        {
            DeleteTempRoots(roots);
        }
    }

    [Fact]
    public void LayoutMig_BothExist_KeepsTargetAndLegacy()
    {
        var roots = NewTempRoots();
        try
        {
            var root = roots.Root;
            Write(Path.Combine(root, "userprefs.json"), "legacy-prefs");
            Write(Path.Combine(root, "Data", "userprefs.json"), "new-prefs");
            Write(Path.Combine(root, "ERP", "Database", "pgsql-data", "PG_VERSION"), "legacy");
            Write(Path.Combine(root, "ERP", "Database", "pgsql-data", "legacy-only"), "legacy");
            Write(Path.Combine(root, "Data", "pgsql-data", "PG_VERSION"), "new");

            LayoutMig.Run(roots);

            Assert.Equal("new-prefs", Read(Path.Combine(root, "Data", "userprefs.json")));
            Assert.Equal("legacy-prefs", Read(Path.Combine(root, "userprefs.json")));
            Assert.Equal("new", Read(Path.Combine(root, "Data", "pgsql-data", "PG_VERSION")));
            Assert.True(File.Exists(Path.Combine(
                root, "ERP", "Database", "pgsql-data", "legacy-only")));
        }
        finally
        {
            DeleteTempRoots(roots);
        }
    }

    [Fact]
    public void LayoutMig_SecondRun_Idempotent()
    {
        var roots = NewTempRoots();
        try
        {
            var root = roots.Root;
            Write(Path.Combine(root, "ERP", "Settings", "lic.stc"), "lic");
            Write(Path.Combine(root, "ERP", "Database", "ShouTech001.db"), "db");

            LayoutMig.Run(roots);
            LayoutMig.Run(roots);

            var data = Path.Combine(root, "Data");
            Assert.Equal("lic", Read(Path.Combine(data, "lic.stc")));
            Assert.Equal("db", Read(Path.Combine(
                data, "ShouTech001", "ShouTech001.db")));
            var folders = Directory.GetDirectories(root)
                .Select(Path.GetFileName)
                .OrderBy(n => n, System.StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(new[] { "Backups", "Data" }, folders);
        }
        finally
        {
            DeleteTempRoots(roots);
        }
    }

    [Fact]
    public void SafeDir_EnsureProtected_CreatesDirectory()
    {
        var dir = Path.Combine(
            Path.GetTempPath(), "shoutech-safedir-" + System.Guid.NewGuid().ToString("N"));
        try
        {
            SafeDir.EnsureProtected(dir);
            Assert.True(Directory.Exists(dir));
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    private static LayoutMig.Roots NewTempRoots()
    {
        var baseDir = Path.Combine(
            Path.GetTempPath(), "shoutech-layout-" + System.Guid.NewGuid().ToString("N"));
        return new LayoutMig.Roots(
            Path.Combine(baseDir, "ShouTech"),
            Path.Combine(baseDir, "Local", "ShouTech"),
            Path.Combine(baseDir, "Roaming", "ShouTech"),
            Path.Combine(baseDir, "ProgramData", "ShouTech"));
    }

    private static void DeleteTempRoots(LayoutMig.Roots roots)
    {
        var baseDir = Path.GetDirectoryName(roots.Root);
        if (baseDir != null && Directory.Exists(baseDir))
            Directory.Delete(baseDir, recursive: true);
    }

    private static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static string Read(string path) => File.ReadAllText(path);

    [Fact]
    public void HasSettings_RequiresHostPortDatabaseUser()
    {
        Assert.True(PgConn.HasSettings("localhost", 5432, "db1", "postgres"));
        Assert.False(PgConn.HasSettings("", 5432, "db1", "postgres"));
        Assert.False(PgConn.HasSettings("localhost", 0, "db1", "postgres"));
        Assert.False(PgConn.HasSettings("localhost", 5432, "bad name", "postgres"));
        Assert.False(PgConn.HasSettings("localhost", 5432, "db1", ""));
    }
}
