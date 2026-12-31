using System;
﻿using System.IO;
using System.Linq;
using System.Text.Json;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using ShouTech.App.Views;
using ShouTech.Domain;
using Xunit;

namespace Kern.Tests;

// Setup-wizard database choice (owner reports 2026-12-02): SQLite is
// the default; a PostgreSQL choice must persist on the company record
// with its connection fields and bundled flag, and the password must
// never appear in the record in plaintext. The bundled password is
// set only by ShouTech employees, and the per-user folder holds
// exactly three folders: Settings, Database, and Backups.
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
            Path.Combine(AppPaths.Settings, "pgsql-vendor.pwd"),
            PgBundle.VendorPasswordPath);

    // Safe place: the Database folder under the per-user app root
    // is the protected place; paths outside the root are left alone.
    [Fact]
    public void SafeDir_RecognizesManagedPaths()
    {
        Assert.True(SafeDir.IsUnderAppRoot(AppPaths.Database));
        Assert.True(SafeDir.IsUnderAppRoot(PgBundle.DataDirectory));
        Assert.True(SafeDir.IsProtectedPath(AppPaths.Database));
        Assert.False(SafeDir.IsProtectedPath(AppPaths.Settings));
        Assert.False(SafeDir.IsUnderAppRoot(Path.GetTempPath()));
        Assert.False(SafeDir.IsUnderAppRoot(""));
        Assert.False(SafeDir.IsUnderAppRoot(null));
    }

    // Three-folder layout: existing installs keep working. The
    // legacy scattered folders move into Settings (user prefs,
    // machine info, user info), Database (company files, bundled
    // PostgreSQL data, sync, attachments), and Backups, with every
    // file's contents intact and only the three folders left.
    [Fact]
    public void LayoutMig_MovesLegacyLayout_IntoThreeFolders()
    {
        var roots = NewTempRoots();
        try
        {
            var root = roots.Root;
            Write(Path.Combine(root, "userprefs.json"), "prefs");
            Write(Path.Combine(root, "serwin.json"), "serwin");
            Write(Path.Combine(root, "Prefs", "001_admin.prefs.json"), "bag");
            Write(Path.Combine(root, "cfg", "device.json"), "device");
            Write(Path.Combine(root, "cfg", "device.id"), "device-id");
            Write(Path.Combine(root, "cfg", "license.local.json"), "license");
            Write(Path.Combine(root, "cfg", "user.dat"), "user-info");
            Write(Path.Combine(root, "Security", "stei-signing.key"), "signing");
            Write(Path.Combine(root, "Security", "pgsql-vendor.pwd"), "vendor");
            Write(Path.Combine(root, "sec", "xpt.key"), "xpt");
            Write(Path.Combine(roots.RoamingShouTech, "pos-settings.json"), "pos");
            Write(Path.Combine(roots.RoamingShouTech, "barcode-design.cfg"), "barcode");
            Write(Path.Combine(roots.ProgramDataShouTech, "sec", "bkpkey.dat"), "bkp");
            Write(Path.Combine(roots.LocalShouTech, "einvoice", "cert.csid.protected"), "csid");
            Write(Path.Combine(root, "data", "companies.json"), "companies");
            Write(Path.Combine(root, "data", "pgsql-data", "PG_VERSION"), "16");
            Write(Path.Combine(root, "data", "pgsql-data", "base", "file"), "pgdata");
            Write(Path.Combine(root, "data", "extra.dat"), "extra");
            Write(Path.Combine(root, "sync", "queue.json"), "queue");
            Write(Path.Combine(root, "sync", "snapshots", "users.json"), "snap");
            Write(Path.Combine(roots.LocalShouTech, "Attachments", "co", "key"), "attachment");
            Write(Path.Combine(root, "Database", "ShouTech001.db"), "db");
            Write(Path.Combine(root, "Backups", "001", "backup.zip"), "backup");

            LayoutMig.Run(roots);

            var settings = Path.Combine(root, "Settings");
            var database = Path.Combine(root, "Database");
            Assert.Equal("prefs", Read(Path.Combine(settings, "userprefs.json")));
            Assert.Equal("serwin", Read(Path.Combine(settings, "serwin.json")));
            Assert.Equal("bag", Read(Path.Combine(settings, "001_admin.prefs.json")));
            Assert.Equal("device", Read(Path.Combine(settings, "device.json")));
            Assert.Equal("device-id", Read(Path.Combine(settings, "device.id")));
            Assert.Equal("license", Read(Path.Combine(settings, "license.local.json")));
            Assert.Equal("user-info", Read(Path.Combine(settings, "user.dat")));
            Assert.Equal("signing", Read(Path.Combine(settings, "stei-signing.key")));
            Assert.Equal("vendor", Read(Path.Combine(settings, "pgsql-vendor.pwd")));
            Assert.Equal("xpt", Read(Path.Combine(settings, "xpt.key")));
            Assert.Equal("pos", Read(Path.Combine(settings, "pos-settings.json")));
            Assert.Equal("barcode", Read(Path.Combine(settings, "barcode-design.cfg")));
            Assert.Equal("bkp", Read(Path.Combine(settings, "bkpkey.dat")));
            Assert.Equal("csid", Read(Path.Combine(settings, "einvoice", "cert.csid.protected")));

            Assert.Equal("companies", Read(Path.Combine(database, "companies.json")));
            Assert.Equal("16", Read(Path.Combine(database, "pgsql-data", "PG_VERSION")));
            Assert.Equal("pgdata", Read(Path.Combine(database, "pgsql-data", "base", "file")));
            Assert.Equal("extra", Read(Path.Combine(database, "extra.dat")));
            Assert.Equal("queue", Read(Path.Combine(database, "sync", "queue.json")));
            Assert.Equal("snap", Read(Path.Combine(database, "sync", "snapshots", "users.json")));
            Assert.Equal("attachment", Read(Path.Combine(database, "Attachments", "co", "key")));
            Assert.Equal("db", Read(Path.Combine(database, "ShouTech001.db")));
            Assert.Equal("backup", Read(Path.Combine(root, "Backups", "001", "backup.zip")));

            var folders = Directory.GetDirectories(root)
                .Select(Path.GetFileName)
                .OrderBy(n => n, System.StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(new[] { "Backups", "Database", "Settings" }, folders);
            Assert.False(File.Exists(Path.Combine(root, "userprefs.json")));
            Assert.False(Directory.Exists(Path.Combine(root, "data")));
            Assert.False(Directory.Exists(Path.Combine(root, "cfg")));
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
            Write(Path.Combine(root, "Settings", "userprefs.json"), "new-prefs");
            Write(Path.Combine(root, "data", "companies.json"), "legacy-companies");
            Write(Path.Combine(root, "Database", "companies.json"), "new-companies");
            Write(Path.Combine(root, "data", "pgsql-data", "PG_VERSION"), "legacy");
            Write(Path.Combine(root, "data", "pgsql-data", "legacy-only"), "legacy");
            Write(Path.Combine(root, "Database", "pgsql-data", "PG_VERSION"), "new");

            LayoutMig.Run(roots);

            Assert.Equal("new-prefs", Read(Path.Combine(root, "Settings", "userprefs.json")));
            Assert.Equal("legacy-prefs", Read(Path.Combine(root, "userprefs.json")));
            Assert.Equal("new-companies", Read(Path.Combine(root, "Database", "companies.json")));
            Assert.Equal("legacy-companies", Read(Path.Combine(root, "data", "companies.json")));
            Assert.Equal("new", Read(Path.Combine(root, "Database", "pgsql-data", "PG_VERSION")));
            Assert.False(File.Exists(Path.Combine(root, "Database", "pgsql-data", "legacy-only")));
            Assert.True(File.Exists(Path.Combine(root, "data", "pgsql-data", "legacy-only")));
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
            Write(Path.Combine(root, "userprefs.json"), "prefs");
            Write(Path.Combine(root, "data", "companies.json"), "companies");
            Write(Path.Combine(root, "data", "pgsql-data", "PG_VERSION"), "16");

            LayoutMig.Run(roots);
            LayoutMig.Run(roots);

            Assert.Equal("prefs", Read(Path.Combine(root, "Settings", "userprefs.json")));
            Assert.Equal("companies", Read(Path.Combine(root, "Database", "companies.json")));
            Assert.Equal("16", Read(Path.Combine(root, "Database", "pgsql-data", "PG_VERSION")));
            var folders = Directory.GetDirectories(root)
                .Select(Path.GetFileName)
                .OrderBy(n => n, System.StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(new[] { "Backups", "Database", "Settings" }, folders);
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
            Path.Combine(baseDir, "ERP"),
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
    [Theory]
    [InlineData("license.local", "", "443", true, "license.local", "license.local", 443)]
    [InlineData("license.local", "10.0.0.8", "8443", true, "license.local", "10.0.0.8", 8443)]
    [InlineData("[2001:db8::10]", "[2001:db8::11]", "443", true, "2001:db8::10", "2001:db8::11", 443)]
    [InlineData("bad host", "10.0.0.8", "443", false, "", "", 0)]
    [InlineData("license.local", "https://evil.local", "443", false, "", "", 0)]
    [InlineData("license.local", "", "0", false, "", "", 0)]
    [InlineData("license.local", "", "65536", false, "", "", 0)]
    [InlineData("license.local", "", "abc", false, "", "", 0)]
    [InlineData("", "10.0.0.8", "443", false, "", "", 0)]
    public void LicenseNetworkEndpoint_ValidatesTlsHostAndConnectionAddress(
        string hostInput, string addressInput, string portInput, bool expected,
        string expectedHost, string expectedAddress, int expectedPort)
    {
        var parsed = PgServerDetailsWin.TryParseLicenseNetworkEndpoint(
            hostInput, addressInput, portInput,
            out var host, out var address, out var port);

        Assert.Equal(expected, parsed);
        if (expected)
        {
            Assert.Equal(expectedHost, host);
            Assert.Equal(expectedAddress, address);
            Assert.Equal(expectedPort, port);
        }
    }

    [Theory]
    [InlineData("db01", "db01", 5432, true)]
    [InlineData("db01:5433", "db01", 5433, true)]
    [InlineData("10.0.0.12:5432", "10.0.0.12", 5432, true)]
    [InlineData("[2001:db8::10]:5434", "2001:db8::10", 5434, true)]
    [InlineData("2001:db8::10", "2001:db8::10", 5432, true)]
    [InlineData("db01:0", "", 0, false)]
    [InlineData("db01:65536", "", 0, false)]
    [InlineData("db01:abc", "", 0, false)]
    [InlineData("", "", 0, false)]
    [InlineData(":5432", "", 0, false)]
    [InlineData("db host", "", 0, false)]
    public void PgServerAddress_ParsesHostAndOptionalPort(
        string input, string expectedHost, int expectedPort, bool expected)
    {
        var parsed = PgServerDetailsWin.TryParseAddress(input, out var host, out var port);
        Assert.Equal(expected, parsed);
        if (expected)
        {
            Assert.Equal(expectedHost, host);
            Assert.Equal(expectedPort, port);
        }
    }

}
