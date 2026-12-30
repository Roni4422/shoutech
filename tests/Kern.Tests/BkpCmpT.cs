using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.App;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Complete-backup contract (owner concern 2026-12-30: the backup
/// skipped users). A complete backup must carry identity (users with
/// password hashes, roles, permission grants), audit, settings,
/// preference/design files and empty tables, and a clean restore must
/// return a company its non-admin user can actually log into with the
/// same permissions. The exchange package keeps the opposite contract.
/// Execution requires Windows (DPAPI signing key), like StiRtT.
/// </summary>
public class CompleteBackupTests : IDisposable
{
    public void Dispose()
    {
        AppHost.Permissions.Clear();
        AppState.CurrentUser = null;
    }

    [Fact]
    public async Task CompleteBackup_RestoresUsersPermissionsSettingsFiles_AndLoginWorks()
    {
        var root = Path.Combine(Path.GetTempPath(), "bkpcmp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var srcPath = Path.Combine(root, "src.db");
        var dstPath = Path.Combine(root, "dst.db");
        var pkgPath = Path.Combine(root, "backup.stb");
        var exchangePath = Path.Combine(root, "exchange.stei");
        var code = "BKC" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var prefsPath = Path.Combine(AppPaths.Settings, $"{code}_clerk.prefs.json");
        var designDir = Path.Combine(AppPaths.Settings, "Designs", "BKPTEST");
        var designPath = Path.Combine(designDir, "invoice.inv");
        var barcodeCfgPath = Path.Combine(AppPaths.Settings, "bcd.stc");
        var externalImagePath = Path.Combine(root, "legacy-item.png");
        var barcodeCfgBefore = File.Exists(barcodeCfgPath)
            ? File.ReadAllBytes(barcodeCfgPath) : null;
        var previousUser = AppState.CurrentUser;
        var previousCompany = AppState.CurrentCompanyCode;
        try
        {
            Assert.True((await TstMig.ApplyAllAsync("SQLite", srcPath)).Success);
            Assert.True((await TstMig.ApplyAllAsync("SQLite", dstPath)).Success);
            SeedSource(srcPath, code);

            Directory.CreateDirectory(AppPaths.Settings);
            Directory.CreateDirectory(designDir);
            File.WriteAllText(prefsPath, "{\"theme\":\"slate\",\"language\":\"ar\"}");
            File.WriteAllText(designPath, "design-bytes-" + code);
            // Stage 5 residuals: barcode designer working file and a
            // legacy external item image outside the database.
            File.WriteAllText(barcodeCfgPath, "barcode-cfg-" + code);
            File.WriteAllBytes(externalImagePath,
                Encoding.UTF8.GetBytes("legacy-image-" + code));
            using (var src = Open(srcPath))
                Exec(src, $"INSERT INTO items (item_id, company_id, code, name, image_path) VALUES (777,'{code}','EXT-IMG','External image item','{externalImagePath}')");

            AppState.CurrentUser = new UserInfo
                { Id = "admin1", Username = "admin", FullName = "Admin", CompanyId = code };
            AppState.SetCompany(code, "Backup Co", "Backup Co");
            AppHost.Permissions.GrantAllCatalogPermissions("admin1");

            PointAppAt(srcPath);
            var fingerprintsBefore = Fingerprints(srcPath, code);
            var backup = await SteiSvc.ExportBackupAsync(pkgPath, "password123");
            Assert.True(backup.Success, backup.Message);

            var manifest = await SteiSvc.ReadManifestAsync(pkgPath);
            Assert.True(manifest.CompleteBackup);
            Assert.Equal("CompanyBackup", manifest.DataScope);
            Assert.Contains("users", manifest.IncludedTables);
            Assert.Contains("roles", manifest.IncludedTables);
            Assert.Contains("brands", manifest.IncludedTables); // empty table travels
            Assert.Equal(0, manifest.TableRowCounts["brands"]);
            Assert.Contains("users-and-permissions", manifest.IncludedStores);
            Assert.Contains("preferences", manifest.IncludedStores);
            Assert.Contains("design-files", manifest.IncludedStores);
            Assert.Contains("external-item-files", manifest.IncludedStores);
            Assert.Contains(manifest.ExcludedStores, x => x.StartsWith("license-and-trial"));
            Assert.True(manifest.FileCount >= 2);

            // Exchange package: identity still excluded, and ordinary
            // import refuses the complete-backup package.
            var exchange = await SteiSvc.ExportAsync(exchangePath, "password123");
            Assert.True(exchange.Success, exchange.Message);
            var exchangeManifest = await SteiSvc.ReadManifestAsync(exchangePath);
            Assert.False(exchangeManifest.CompleteBackup);
            Assert.DoesNotContain("users", exchangeManifest.IncludedTables);

            // Clean target: company shell only, a stray brand row that
            // the empty brands table in the backup must clear, and the
            // preference/design files deleted.
            using (var dst = Open(dstPath))
            {
                Exec(dst, $"INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code, language_code, is_active, is_deleted, created_at) VALUES ('{code}','{code}','Shell','Shell','SAR','en',1,0,'2026-01-01T00:00:00')");
                Exec(dst, $"INSERT INTO brands (brand_id, company_id, brand_code, brand_name_ar, brand_name_en) VALUES (99,'{code}','STRAY','Stray','Stray')");
            }
            File.Delete(prefsPath);
            // Backup migrated the legacy Designs folder into the
            // opaque container and deleted the visible folder.
            Assert.False(Directory.Exists(designDir));
            var designContainer = Path.Combine(AppPaths.Settings, "dsg.stc");
            if (File.Exists(designContainer)) File.Delete(designContainer);
            File.Delete(barcodeCfgPath);
            File.Delete(externalImagePath);

            PointAppAt(dstPath);
            await Assert.ThrowsAsync<InvalidDataException>(
                () => SteiSvc.ImportAsync(pkgPath, "password123", simulation: false));

            var restore = await SteiSvc.ImportForRestoreAsync(pkgPath, "password123");
            Assert.True(restore.Success,
                restore.Message + " | " + string.Join(" ; ", restore.Errors));

            var fingerprintsAfter = Fingerprints(dstPath, code);
            foreach (var pair in fingerprintsBefore)
                Assert.Equal(pair.Value, fingerprintsAfter[pair.Key]);

            using (var dst = Open(dstPath))
            {
                Assert.Equal("0", Scalar(dst, "SELECT CAST(COUNT(*) AS TEXT) FROM brands"));
                // Audit seed travelled (restore adds its own audit row).
                Assert.Equal("1", Scalar(dst,
                    "SELECT CAST(COUNT(*) AS TEXT) FROM security_audit_log WHERE event_type='LOGIN' AND username='clerk'"));
                Assert.Equal("Backup Co", Scalar(dst,
                    $"SELECT company_name_en FROM companies WHERE company_code='{code}'"));
            }
            // Preferences travel in the database, never back to a
            // plaintext preference file.
            Assert.False(File.Exists(prefsPath));
            Assert.False(File.Exists(designPath));
            Assert.True(File.Exists(Path.Combine(AppPaths.Settings, "dsg.stc")));
            Assert.Equal("barcode-cfg-" + code, File.ReadAllText(barcodeCfgPath));
            using (var dst = Open(dstPath))
            {
                var restoredImage = Scalar(dst,
                    "SELECT image_path FROM items WHERE code='EXT-IMG'");
                Assert.NotEqual(externalImagePath, restoredImage);
                Assert.Equal("legacy-image-" + code,
                    File.ReadAllText(restoredImage));
            }

            // The proof that matters: the non-admin user logs in with
            // the original password and holds exactly the backed-up
            // permissions.
            AppHost.Permissions.Clear();
            AppState.CurrentUser = null;
            AppState.SetCompany(code, "Backup Co", "Backup Co");
            var login = await new AuthServ().LoginAsync("clerk", "1234");
            Assert.True(login.Success, login.Message);
            Assert.NotNull(login.User);
            Assert.True(AppHost.Permissions.Has("BACKUP.CREATE"));
            Assert.False(AppHost.Permissions.Has("BACKUP.RESTORE"));
        }
        finally
        {
            AppHost.Permissions.Clear();
            AppState.CurrentUser = previousUser;
            AppState.CurrentCompanyCode = previousCompany;
            try { if (File.Exists(prefsPath)) File.Delete(prefsPath); } catch (Exception ex) { Console.WriteLine(ex.Message); }
            try { if (Directory.Exists(designDir)) Directory.Delete(designDir, true); } catch (Exception ex) { Console.WriteLine(ex.Message); }
            try
            {
                if (barcodeCfgBefore is null) File.Delete(barcodeCfgPath);
                else File.WriteAllBytes(barcodeCfgPath, barcodeCfgBefore);
            } catch (Exception ex) { Console.WriteLine(ex.Message); }
            try { Directory.Delete(root, true); } catch (Exception ex) { Console.WriteLine(ex.Message); }
        }
    }

    private static void SeedSource(string path, string code)
    {
        using var db = Open(path);
        Exec(db, $"INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code, language_code, is_active, is_deleted, created_at) VALUES ('{code}','{code}','شركة النسخ','Backup Co','SAR','ar',1,0,'2026-01-01T00:00:00')");
        var admin = PwdHash.Create("admin123");
        var clerk = PwdHash.Create("1234");
        Exec(db, $"INSERT INTO users (user_id, company_id, username, password_hash, password_salt, full_name, full_name_ar, full_name_en, is_active, is_deleted) VALUES ('admin1','{code}','admin','{admin.Hash}','{admin.Salt}','Admin','مدير','Admin',1,0),('clerk1','{code}','clerk','{clerk.Hash}','{clerk.Salt}','Clerk','موظف','Clerk',1,0)");
        Exec(db, $"INSERT INTO roles (role_id, company_id, role_code, role_name, is_active, is_deleted) VALUES (501,'{code}','ROLE_CLERK','Clerk',1,0)");
        Exec(db, "INSERT INTO user_roles (user_id, role_id) VALUES ('clerk1',501)");
        Exec(db, "INSERT INTO role_permissions (role_id, permission_id) SELECT 501, permission_id FROM permissions WHERE permission_code='BACKUP.CREATE'");
        Exec(db, "INSERT INTO user_permissions (user_id, permission_id, effect) SELECT 'clerk1', permission_id, 0 FROM permissions WHERE permission_code='BACKUP.RESTORE'");
        Exec(db, $"INSERT INTO security_audit_log (company_id, user_id, username, event_type, details) VALUES ('{code}','clerk1','clerk','LOGIN','seed')");
        Exec(db, "INSERT INTO user_preferences (scope, owner_key, pref_key, value_json, updated_utc) VALUES ('user','clerk','window.geometry','{\"w\":900}','2026-01-01T00:00:00')");
        Exec(db, $"INSERT INTO warehouses (warehouse_id, company_id, card_no, warehouse_code, warehouse_name_ar, warehouse_name_en, is_default, is_active, is_deleted) VALUES (1,'{code}',1,100,'الرئيسي','Main',1,1,0)");
    }

    private static Dictionary<string, string> Fingerprints(string path, string code)
    {
        var tables = new[]
        {
            "users", "roles", "user_roles", "role_permissions",
            "user_permissions", "warehouses", "user_preferences"
        };
        var result = new Dictionary<string, string>();
        using var db = Open(path);
        foreach (var table in tables)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = $"SELECT * FROM {table} ORDER BY 1, 2;";
            using var reader = cmd.ExecuteReader();
            var sb = new StringBuilder();
            var rows = 0;
            while (reader.Read())
            {
                rows++;
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    // Permission ids may be remapped by code on restore;
                    // the grant identity is asserted via login instead.
                    if (table is "role_permissions" or "user_permissions"
                        && reader.GetName(i) == "permission_id")
                        continue;
                    sb.Append(reader.IsDBNull(i) ? "<null>" : reader.GetValue(i)).Append('|');
                }
                sb.AppendLine();
            }
            result[table] = rows + ":" + Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
        }
        _ = code;
        return result;
    }

    private static void PointAppAt(string sqlitePath)
    {
        var settings = AppCfgSvc.Current;
        settings.ConnectionStrings["Default"] = new ConnectionStringSettings
        {
            Provider = "SQLite",
            ConnectionString = sqlitePath
        };
        settings.Database ??= new DatabaseSettings();
        settings.Database.DefaultProvider = "SQLite";
    }

    private static SqliteConnection Open(string path)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWrite,
            ForeignKeys = true
        }.ToString());
        db.Open();
        return db;
    }

    private static void Exec(SqliteConnection db, string sql)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static string Scalar(SqliteConnection db, string sql)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToString(cmd.ExecuteScalar()) ?? "";
    }
}
