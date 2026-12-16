using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.App;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Defect B regression coverage: the STEI package engine behind DatWin
/// export/import (Services/Backup.cs SteiSvc) must round-trip a real
/// company database losslessly. These tests run the REAL services against
/// real migrated SQLite databases and pin the failure modes found in the
/// 2026-11-17 reproduction:
///   * posted journal entries were uninsertable (posting-guard trigger),
///   * alphabetical table order violated foreign keys (total rollback),
///   * the export company filter leaked other companies' rows,
///   * re-imports silently dropped rows and misreported the counts.
/// Execution requires Windows (the test host is net8.0-windows and the
/// signing key is DPAPI-protected); the same scenarios are verified
/// headlessly on any OS by the STEI harness described in
/// docs/DATWIN_ROUNDTRIP.md.
/// </summary>
public class SteiRoundTripTests : IDisposable
{
    public void Dispose()
    {
        AppHost.Permissions.Clear();
        AppState.CurrentUser = null;
    }

    [Fact]
    public void BuildManifest_SeparatesCompanyIdFromCompanyCode()
    {
        var previousUser = AppState.CurrentUser;
        var previousCode = AppState.CurrentCompanyCode;
        var previousName = AppState.CurrentCompanyName;
        var previousNameEn = AppState.CurrentCompanyNameEn;
        try
        {
            AppState.CurrentUser = new UserInfo
            {
                Id = "user-1",
                Username = "admin",
                FullName = "Administrator",
                CompanyId = "company-id-1"
            };
            AppState.SetCompany("company-code-1", "Company Local", "Company English");

            var manifest = SteiSvc.BuildManifest("SQLite");

            Assert.Equal("company-id-1", manifest.SourceCompanyId);
            Assert.Equal("company-code-1", manifest.SourceCompanyCode);
        }
        finally
        {
            AppState.CurrentUser = previousUser;
            AppState.SetCompany(previousCode, previousName, previousNameEn);
        }
    }

    [Fact]
    public void Crypto_RoundTrip_PreservesPayload_AndRejectsWrongPassword()
    {
        var payload = Encoding.UTF8.GetBytes("فاتورة INV-001 — 109.25 — 2026-01-15");
        var (cipher, salt, nonce, tag) = SteiCrypto.Encrypt(payload, "correct horse");

        var plain = SteiCrypto.Decrypt(cipher, "correct horse", salt, nonce, tag);
        Assert.Equal(payload, plain);

        Assert.ThrowsAny<CryptographicException>(() =>
            SteiCrypto.Decrypt(cipher, "wrong password", salt, nonce, tag));
    }

    [Fact]
    public async Task ExportImport_RoundTrip_IsLossless_AndHonestOnReimport()
    {
        var root = Path.Combine(Path.GetTempPath(), "stei-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var srcPath = Path.Combine(root, "src.db");
        var dstPath = Path.Combine(root, "dst.db");
        var pkgPath = Path.Combine(root, "pkg.stei");

        var previousUser = AppState.CurrentUser;
        var previousCompany = AppState.CurrentCompanyCode;
        try
        {
            Assert.True((await TstMig.ApplyAllAsync("SQLite", srcPath)).Success);
            Assert.True((await TstMig.ApplyAllAsync("SQLite", dstPath)).Success);

            SeedSource(srcPath);
            using (var dst = Open(dstPath))
                Exec(dst, "INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code, language_code, is_active, is_deleted, created_at) " +
                          "VALUES ('C1','C1','شركة الشام التجارية','Sham Trading Co','SAR','en',1,0,'2026-01-01T00:00:00')");

            AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", FullName = "Admin", CompanyId = "C1" };
            AppState.SetCompany("C1", "Sham Trading Co", "Sham Trading Co");
            // Step 10: STEI imports are gated on DATA.IMPORT in the
            // service layer — the test session holds the full catalog,
            // like a signed-in administrator.
            AppHost.Permissions.GrantAllCatalogPermissions("u1");

            PointAppAt(srcPath);
            var export = await SteiSvc.ExportAsync(pkgPath, "password123");
            Assert.True(export.Success, export.Message);

            PointAppAt(dstPath);
            var import = await SteiSvc.ImportAsync(pkgPath, "password123", simulation: false);
            Assert.True(import.Success, import.Message + " | " + string.Join(" ; ", import.Errors));
            Assert.Equal(0, import.FailedRows);
            Assert.Equal(export.Rows, import.Rows);

            using (var dst = Open(dstPath))
            {
                // Arabic text, decimal and NULL survived exactly. (Step 2:
                // the sample master row lives in the ONE canonical chart,
                // chart_of_accounts — the legacy accounts table was merged
                // into it and dropped by migration 059.)
                Assert.Equal("الحساب الرئيسي", Scalar(dst, "SELECT name_ar FROM chart_of_accounts WHERE account_id='A110'"));
                Assert.Equal("15.5", Scalar(dst, "SELECT CAST(tax_rate AS TEXT) FROM chart_of_accounts WHERE account_id='A110'"));
                Assert.Equal("", Scalar(dst, "SELECT IFNULL(updated_at,'') FROM chart_of_accounts WHERE account_id='A110'"));

                // The posted journal entry landed AS POSTED (status=1) —
                // impossible before the trigger-suspension fix.
                Assert.Equal("1", Scalar(dst, "SELECT CAST(status AS TEXT) FROM journal_entries WHERE journal_entry_id='JE-1'"));
                Assert.Equal("2", Scalar(dst, "SELECT CAST(COUNT(*) AS TEXT) FROM journal_entry_lines WHERE journal_entry_id='JE-1'"));

                // Posting-guard triggers were restored after the import.
                Assert.Equal("1", Scalar(dst, "SELECT CAST(COUNT(*) AS TEXT) FROM sqlite_master WHERE type='trigger' AND name='trg_journal_post_insert_requires_open_period'"));

                // FK-ordered tables landed (child rows whose parents sort later).
                Assert.Equal("1", Scalar(dst, "SELECT CAST(COUNT(*) AS TEXT) FROM fiscal_periods"));
                Assert.Equal("1", Scalar(dst, "SELECT CAST(COUNT(*) AS TEXT) FROM sales_document_lines"));

                // No cross-company leak: the C2-only brand stayed out.
                Assert.Equal("0", Scalar(dst, "SELECT CAST(COUNT(*) AS TEXT) FROM brands"));
            }

            // Re-import: succeeds, inserts nothing, and SAYS so.
            var reimport = await SteiSvc.ImportAsync(pkgPath, "password123", simulation: false);
            Assert.True(reimport.Success, reimport.Message);
            Assert.Equal(0, reimport.Rows);
            Assert.Equal(export.Rows, reimport.SkippedDuplicates);

            // A company restore must not erase another company's child rows.
            using (var dst = Open(dstPath))
            {
                Exec(dst, "INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code, language_code, is_active, is_deleted, created_at) " +
                          "VALUES ('C2','C2','شركة أخرى','Other Co','SAR','en',1,0,'2026-01-01T00:00:00')");
                Exec(dst, "INSERT INTO sales_documents (doc_id, company_id, doc_kind, doc_no, doc_date, currency_code, exchange_rate, subtotal, discount_amount, tax_amount, grand_total, paid_amount, status, created_at, is_deleted, payment_method) " +
                          "VALUES (2,'C2','INV','C2-INV-001','2026-01-16','SAR',1.0,20.00,0.00,3.00,23.00,0.00,'Posted','2026-01-16T10:30:00',0,'Cash')");
                Exec(dst, "INSERT INTO sales_document_lines (line_id, doc_id, line_no, description, qty, unit_price, discount_pct, tax_rate, line_subtotal, line_tax, line_total) " +
                          "VALUES (2,2,1,'Other company line',1.0,20.00,0.0,15.0,20.00,3.00,23.00)");
            }

            var restore = await SteiSvc.ImportForRestoreAsync(pkgPath, "password123");
            Assert.True(restore.Success, restore.Message + " | " + string.Join(" ; ", restore.Errors));
            using (var dst = Open(dstPath))
            {
                Assert.Equal("1", Scalar(dst, "SELECT CAST(COUNT(*) AS TEXT) FROM sales_document_lines WHERE doc_id=1"));
                Assert.Equal("1", Scalar(dst, "SELECT CAST(COUNT(*) AS TEXT) FROM sales_document_lines WHERE doc_id=2"));
                Assert.Equal("1", Scalar(dst, "SELECT CAST(COUNT(*) AS TEXT) FROM sales_documents WHERE company_id='C2'"));
            }
        }
        finally
        {
            AppHost.Permissions.Clear();
            AppState.CurrentUser = previousUser;
            AppState.CurrentCompanyCode = previousCompany;
            try { Directory.Delete(root, recursive: true); } catch (Exception cleanupEx) { Console.WriteLine($"Temp cleanup failed: {cleanupEx.Message}"); }
        }
    }

    [Fact]
    public async Task CreateBackup_LegacyZeroTotalInvoice_AppearsInBackupList()
    {
        var root = Path.Combine(Path.GetTempPath(), "backup-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "company.db");
        var companyCode = "BKP" + Guid.NewGuid().ToString("N")[..8];
        var backupDirectory = AppPaths.CompanyBackup(companyCode);

        var previousUser = AppState.CurrentUser;
        var previousCompany = AppState.CurrentCompanyCode;
        var previousName = AppState.CurrentCompanyName;
        var previousNameEn = AppState.CurrentCompanyNameEn;
        var settings = AppCfgSvc.Current;
        var previousProvider = settings.Database?.DefaultProvider;
        var hadConnection = settings.ConnectionStrings.TryGetValue("Default", out var previousConnection);
        try
        {
            Assert.True((await TstMig.ApplyAllAsync("SQLite", dbPath)).Success);
            SeedSource(dbPath);
            using (var db = Open(dbPath))
            {
                // History that predates the positive-total entry rule.
                // It must not make the company's own backup impossible.
                Exec(db, "UPDATE sales_documents SET doc_kind='SAL', grand_total=0 WHERE doc_id=1");
            }

            AppState.CurrentUser = new UserInfo
            {
                Id = "u1", Username = "admin", FullName = "Admin", CompanyId = "C1"
            };
            AppState.SetCompany(companyCode, "Backup Test", "Backup Test");
            AppHost.Permissions.GrantAllCatalogPermissions("u1");
            PointAppAt(dbPath);

            var backup = new BkpServ(AppHost.Logging, null!, null!, AppHost.Permissions);
            var createdPath = await backup.CreateBackupAsync(companyCode, "regression");

            Assert.EndsWith(".stb", createdPath, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(createdPath));
            var listed = backup.ListBackups(companyCode);
            Assert.Single(listed);
            Assert.Equal(createdPath, listed[0].FilePath);
            Assert.True(await backup.ValidateBackupAsync(createdPath));

            // The same legacy row is still rejected by an ordinary
            // import; only the backup/restore mirror preserves it.
            var packagePath = Path.Combine(root, "ordinary-import.stei");
            var export = await SteiSvc.ExportAsync(packagePath, "password123");
            Assert.True(export.Success, export.Message);
            var simulation = await SteiSvc.ImportAsync(
                packagePath, "password123", simulation: true);
            Assert.False(simulation.Success);
            Assert.Contains(simulation.Errors, error =>
                error.Contains("greater than zero", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            AppHost.Permissions.Clear();
            AppState.CurrentUser = previousUser;
            AppState.SetCompany(previousCompany, previousName, previousNameEn);
            if (settings.Database is not null)
                settings.Database.DefaultProvider = previousProvider ?? "SQLite";
            if (hadConnection && previousConnection is not null)
                settings.ConnectionStrings["Default"] = previousConnection;
            else
                settings.ConnectionStrings.Remove("Default");
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(backupDirectory, recursive: true); }
            catch (Exception cleanupEx) { Console.WriteLine($"Backup cleanup failed: {cleanupEx.Message}"); }
            try { Directory.Delete(root, recursive: true); }
            catch (Exception cleanupEx) { Console.WriteLine($"Temp cleanup failed: {cleanupEx.Message}"); }
        }
    }

    /// <summary>
    /// Review item 8: a backup is only proven by restoring it. The drill
    /// must restore the package into a throwaway migrated database,
    /// pass integrity/foreign-key checks there, and match journal and
    /// document control totals against both the package and the live
    /// source — then delete the temporary database. After the live
    /// company moves on, the same drill still passes against the
    /// package and honestly reports that it no longer matches source.
    /// </summary>
    [Fact]
    public async Task RestoreDrill_RestoresToTempDatabase_AndMatchesControlTotals()
    {
        var root = Path.Combine(Path.GetTempPath(), "drill-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "company.db");
        var companyCode = "DRL" + Guid.NewGuid().ToString("N")[..8];
        var backupDirectory = AppPaths.CompanyBackup(companyCode);

        var previousUser = AppState.CurrentUser;
        var previousCompany = AppState.CurrentCompanyCode;
        var previousName = AppState.CurrentCompanyName;
        var previousNameEn = AppState.CurrentCompanyNameEn;
        var settings = AppCfgSvc.Current;
        var previousProvider = settings.Database?.DefaultProvider;
        var hadConnection = settings.ConnectionStrings.TryGetValue("Default", out var previousConnection);
        try
        {
            Assert.True((await TstMig.ApplyAllAsync("SQLite", dbPath)).Success);
            SeedSource(dbPath);

            AppState.CurrentUser = new UserInfo
            {
                Id = "u1", Username = "admin", FullName = "Admin", CompanyId = "C1"
            };
            AppState.SetCompany(companyCode, "Drill Test", "Drill Test");
            AppHost.Permissions.GrantAllCatalogPermissions("u1");
            PointAppAt(dbPath);

            var backup = new BkpServ(AppHost.Logging, null!, null!, AppHost.Permissions);
            // Creation itself runs the drill before retaining the file.
            var createdPath = await backup.CreateBackupAsync(companyCode, "drill");
            Assert.True(File.Exists(createdPath));

            var drill = await backup.RunRestoreDrillAsync(createdPath);
            Assert.True(drill.Success, drill.Message + " | " + string.Join(" ; ", drill.Errors));
            Assert.True(drill.IntegrityOk);
            Assert.True(drill.ForeignKeysOk);
            Assert.True(drill.RestoredMatchesPackage);
            Assert.True(drill.RestoredMatchesSource);
            Assert.True(drill.TempCleanedUp);
            Assert.Equal(1, drill.Restored.JournalEntries);
            Assert.Equal(2, drill.Restored.JournalLines);
            Assert.Equal(109.25m, drill.Restored.JournalDebit);
            Assert.Equal(109.25m, drill.Restored.JournalCredit);
            Assert.Equal(1, drill.Restored.SalesDocuments);
            Assert.Equal(109.25m, drill.Restored.SalesTotal);
            Assert.Equal(0, drill.Restored.PurchaseDocuments);
            Assert.Equal(drill.Package.JournalDebit, drill.Source.JournalDebit);

            // The drill is audited as a drill — not as a data import —
            // and live data is untouched by it.
            using (var db = Open(dbPath))
            {
                Assert.Equal("1", Scalar(db,
                    "SELECT CAST(COUNT(*) AS TEXT) FROM security_audit_log WHERE event_type='BACKUP_RESTORE_DRILL'"));
                Assert.Equal("0", Scalar(db,
                    "SELECT CAST(COUNT(*) AS TEXT) FROM security_audit_log WHERE event_type='DATA_IMPORT'"));
                Assert.Equal("1", Scalar(db, "SELECT CAST(COUNT(*) AS TEXT) FROM journal_entries"));
            }

            // Live company moves on after the backup: the drill still
            // proves the package, and reports the source drift instead
            // of failing an older, valid backup.
            using (var db = Open(dbPath))
                Exec(db, "INSERT INTO sales_documents (doc_id, company_id, doc_kind, doc_no, doc_date, currency_code, exchange_rate, subtotal, discount_amount, tax_amount, grand_total, paid_amount, status, created_at, is_deleted, payment_method) " +
                         "VALUES (99,'C1','INV','INV-002','2026-01-20','SAR',1.0,10.00,0.00,1.50,11.50,0.00,'Posted','2026-01-20T10:30:00',0,'Cash')");

            var laterDrill = await backup.RunRestoreDrillAsync(createdPath);
            Assert.True(laterDrill.Success, laterDrill.Message);
            Assert.True(laterDrill.RestoredMatchesPackage);
            Assert.False(laterDrill.RestoredMatchesSource);
            Assert.Equal(1, laterDrill.Restored.SalesDocuments);
            Assert.Equal(2, laterDrill.Source.SalesDocuments);
            Assert.True(laterDrill.TempCleanedUp);
        }
        finally
        {
            AppHost.Permissions.Clear();
            AppState.CurrentUser = previousUser;
            AppState.SetCompany(previousCompany, previousName, previousNameEn);
            if (settings.Database is not null)
                settings.Database.DefaultProvider = previousProvider ?? "SQLite";
            if (hadConnection && previousConnection is not null)
                settings.ConnectionStrings["Default"] = previousConnection;
            else
                settings.ConnectionStrings.Remove("Default");
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(backupDirectory, recursive: true); }
            catch (Exception cleanupEx) { Console.WriteLine($"Backup cleanup failed: {cleanupEx.Message}"); }
            try { Directory.Delete(root, recursive: true); }
            catch (Exception cleanupEx) { Console.WriteLine($"Temp cleanup failed: {cleanupEx.Message}"); }
        }
    }

    /// <summary>
    /// A corrupt package fails the drill with a reason (no throw, no
    /// live-data change, temporary database still cleaned up), and the
    /// drill is governed by BACKUP.VERIFY at the service layer.
    /// </summary>
    [Fact]
    public async Task RestoreDrill_CorruptPackage_FailsCleanly_AndRequiresVerifyPermission()
    {
        var root = Path.Combine(Path.GetTempPath(), "drill-corrupt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "company.db");
        var companyCode = "DRL" + Guid.NewGuid().ToString("N")[..8];
        var backupDirectory = AppPaths.CompanyBackup(companyCode);

        var previousUser = AppState.CurrentUser;
        var previousCompany = AppState.CurrentCompanyCode;
        var previousName = AppState.CurrentCompanyName;
        var previousNameEn = AppState.CurrentCompanyNameEn;
        var settings = AppCfgSvc.Current;
        var previousProvider = settings.Database?.DefaultProvider;
        var hadConnection = settings.ConnectionStrings.TryGetValue("Default", out var previousConnection);
        try
        {
            Assert.True((await TstMig.ApplyAllAsync("SQLite", dbPath)).Success);
            SeedSource(dbPath);

            AppState.CurrentUser = new UserInfo
            {
                Id = "u1", Username = "admin", FullName = "Admin", CompanyId = "C1"
            };
            AppState.SetCompany(companyCode, "Drill Test", "Drill Test");
            AppHost.Permissions.GrantAllCatalogPermissions("u1");
            PointAppAt(dbPath);

            var backup = new BkpServ(AppHost.Logging, null!, null!, AppHost.Permissions);
            var createdPath = await backup.CreateBackupAsync(companyCode, "drill");

            var corruptPath = Path.Combine(root, "corrupt.stb");
            var bytes = await File.ReadAllBytesAsync(createdPath);
            // Flip bytes inside the encrypted payload region.
            for (var i = bytes.Length / 2; i < Math.Min(bytes.Length, bytes.Length / 2 + 64); i++)
                bytes[i] ^= 0xFF;
            await File.WriteAllBytesAsync(corruptPath, bytes);

            var drill = await backup.RunRestoreDrillAsync(corruptPath);
            Assert.False(drill.Success);
            Assert.NotEmpty(drill.Errors);
            Assert.True(drill.TempCleanedUp);

            using (var db = Open(dbPath))
            {
                Assert.Equal("1", Scalar(db, "SELECT CAST(COUNT(*) AS TEXT) FROM journal_entries"));
                Assert.Equal("1", Scalar(db, "SELECT CAST(COUNT(*) AS TEXT) FROM sales_documents"));
            }

            AppHost.Permissions.Clear();
            await Assert.ThrowsAsync<UnauthorizedAccessException>(
                () => backup.RunRestoreDrillAsync(createdPath));
        }
        finally
        {
            AppHost.Permissions.Clear();
            AppState.CurrentUser = previousUser;
            AppState.SetCompany(previousCompany, previousName, previousNameEn);
            if (settings.Database is not null)
                settings.Database.DefaultProvider = previousProvider ?? "SQLite";
            if (hadConnection && previousConnection is not null)
                settings.ConnectionStrings["Default"] = previousConnection;
            else
                settings.ConnectionStrings.Remove("Default");
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(backupDirectory, recursive: true); }
            catch (Exception cleanupEx) { Console.WriteLine($"Backup cleanup failed: {cleanupEx.Message}"); }
            try { Directory.Delete(root, recursive: true); }
            catch (Exception cleanupEx) { Console.WriteLine($"Temp cleanup failed: {cleanupEx.Message}"); }
        }
    }

    /// <summary>
    /// A handcrafted CompanyData package of posted invoices alone
    /// (no GL, no party ledger, no stock) must never land: first
    /// because it is self-signed with a fresh key the package
    /// itself carries (trust must come from outside the package),
    /// and — even after an administrator pins that fingerprint —
    /// because completeness validation refuses posted documents
    /// without their posting companions.
    /// </summary>
    [Fact]
    public async Task HandcraftedPostedInvoicesOnly_SelfSignedRefused_ThenIncompleteRefused()
    {
        var root = Path.Combine(Path.GetTempPath(), "stei-handcrafted-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dstPath = Path.Combine(root, "dst.db");
        var pkgPath = Path.Combine(root, "handcrafted.stei");
        var trustPath = Path.Combine(root, "stei-trusted-keys.txt");
        var previousUser = AppState.CurrentUser;
        var previousCompany = AppState.CurrentCompanyCode;
        try
        {
            Assert.True((await SchemaMigrator.ApplyAllAsync("SQLite", dstPath)).Success);
            using (var dst = Open(dstPath))
                Exec(dst, "INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code, language_code, is_active, is_deleted, created_at) " +
                          "VALUES ('C1','C1','Sham Trading Co','Sham Trading Co','SAR','en',1,0,'2026-01-01T00:00:00')");
            AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", FullName = "Admin", CompanyId = "C1" };
            AppState.SetCompany("C1", "Sham Trading Co", "Sham Trading Co");
            AppHost.Permissions.GrantAllCatalogPermissions("u1");
            PointAppAt(dstPath);

            var fingerprint = WriteHandcraftedPackage(pkgPath);
            SteiSvc.TrustedKeysPathOverride = trustPath; // empty trust file: nothing pinned

            var untrusted = await Assert.ThrowsAsync<CryptographicException>(
                () => SteiSvc.ImportAsync(pkgPath, "password123", simulation: false));
            Assert.Contains("untrusted", untrusted.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(fingerprint, untrusted.Message, StringComparison.OrdinalIgnoreCase);

            // Pinning the fingerprint (the out-of-band trust step)
            // gets past signature trust — completeness still refuses.
            await File.WriteAllTextAsync(trustPath, "# pinned after out-of-band verification\n" + fingerprint + "\n");
            var incomplete = await Assert.ThrowsAsync<InvalidDataException>(
                () => SteiSvc.ImportAsync(pkgPath, "password123", simulation: false));
            Assert.Contains("incomplete", incomplete.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("journal", incomplete.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("party_ledger", incomplete.Message, StringComparison.OrdinalIgnoreCase);

            using var check = Open(dstPath);
            Assert.Equal("0", Scalar(check, "SELECT CAST(COUNT(*) AS TEXT) FROM sales_documents"));
        }
        finally
        {
            SteiSvc.TrustedKeysPathOverride = null;
            AppHost.Permissions.Clear();
            AppState.CurrentUser = previousUser;
            AppState.CurrentCompanyCode = previousCompany;
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(root, recursive: true); } catch (Exception cleanupEx) { Console.WriteLine($"Temp cleanup failed: {cleanupEx.Message}"); }
        }
    }

    /// <summary>Builds a genuine STEI container signed with a FRESH
    /// RSA key (self-signed: the key travels inside the package)
    /// whose payload is one posted sales invoice + its line, with
    /// no journal, party-ledger, or stock companions. Returns the
    /// signing key fingerprint.</summary>
    private static string WriteHandcraftedPackage(string path)
    {
        Dictionary<string, JsonElement> Row(params (string Key, object? Value)[] cells)
            => cells.ToDictionary(c => c.Key,
                c => JsonSerializer.SerializeToElement(c.Value), StringComparer.OrdinalIgnoreCase);
        var tables = new Dictionary<string, List<Dictionary<string, JsonElement>>>(StringComparer.OrdinalIgnoreCase)
        {
            ["sales_documents"] = [Row(
                ("doc_id", 1L), ("company_id", "C1"), ("doc_kind", "SAL"),
                ("doc_no", "SAL-1"), ("doc_date", "2026-01-15"), ("party_id", 7L),
                ("currency_code", "SAR"), ("exchange_rate", 1.0), ("subtotal", 1000.0),
                ("discount_amount", 0.0), ("tax_amount", 0.0), ("grand_total", 1000.0),
                ("paid_amount", 0.0), ("status", "Posted"), ("is_deleted", 0L))],
            ["sales_document_lines"] = [Row(
                ("line_id", 1L), ("doc_id", 1L), ("line_no", 1L),
                ("description", "Handcrafted line"), ("qty", 1.0), ("unit_price", 1000.0),
                ("discount_pct", 0.0), ("tax_rate", 0.0), ("line_subtotal", 1000.0),
                ("line_tax", 0.0), ("line_total", 1000.0))]
        };
        var payload = SteiCrypto.Serialize(new { tables, attachments = Array.Empty<object>() });
        var manifest = new SteiManifest
        {
            DataScope = "CompanyData",
            TableCount = tables.Count,
            RowCount = 2,
            PayloadHash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant(),
            SourceCompanyId = "C1",
            SourceCompanyCode = "C1",
            SourceDatabaseProvider = "SQLite"
        };
        using var signingKey = RSA.Create(3072);
        var publicKey = SteiCrypto.ExportPublicKey(signingKey);
        manifest.SigningKeyFingerprint = SteiCrypto.Fingerprint(publicKey);
        var encrypted = SteiCrypto.Encrypt(payload, "password123");
        manifest.Salt = Convert.ToBase64String(encrypted.Salt);
        manifest.Nonce = Convert.ToBase64String(encrypted.Nonce);
        manifest.Iterations = 310_000;
        manifest.Signature = "";
        var manifestJson = SteiCrypto.Serialize(manifest);
        var signatureData = SHA256.HashData(manifestJson.Concat(SHA256.HashData(payload)).ToArray());
        manifest.Signature = Convert.ToBase64String(SteiCrypto.Sign(signingKey, signatureData));

        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        void Entry(string name, byte[] data)
        {
            var e = zip.CreateEntry(name, CompressionLevel.Optimal);
            using var stream = e.Open();
            stream.Write(data, 0, data.Length);
        }
        Entry("manifest.json", JsonSerializer.SerializeToUtf8Bytes(manifest, new JsonSerializerOptions { WriteIndented = true }));
        Entry("payload.bin", encrypted.Cipher);
        Entry("payload.tag", encrypted.Tag);
        Entry("signing-public.key", publicKey);
        Entry("format.txt", Encoding.UTF8.GetBytes("SHOUTECH-STEI\n"));
        return manifest.SigningKeyFingerprint;
    }

    // ------------------------------------------------------------------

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

    private static void SeedSource(string srcPath)
    {
        using var db = Open(srcPath);
        Exec(db, "INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code, language_code, is_active, is_deleted, created_at) " +
                 "VALUES ('C1','C1','شركة الشام التجارية','Sham Trading Co','SAR','en',1,0,'2026-01-01T00:00:00')");
        Exec(db, "INSERT INTO fiscal_years (fiscal_year_id, company_id, fiscal_year, database_name, start_date, end_date, is_current, is_closed) " +
                 "VALUES (1,'C1',2026,'src','2026-01-01','2026-12-31',1,0)");
        Exec(db, "INSERT INTO fiscal_periods (fiscal_period_id, company_id, fiscal_year_id, period_number, period_name, start_date, end_date, status) " +
                 "VALUES ('P2026-01','C1',1,1,'January','2026-01-01','2026-01-31','OPEN')");
        Exec(db, "INSERT INTO chart_of_accounts (account_id, company_id, account_code, account_name, name_ar, account_type, parent_account_id, is_postable, is_active, is_deleted, created_at, tax_rate, description, updated_at) " +
                 "VALUES ('A110','C1','110','Cash','الحساب الرئيسي','ASSET',NULL,1,1,0,'2026-01-01T00:00:00',15.5,'desc',NULL)," +
                 "       ('A400','C1','400','Sales Revenue','Sales Revenue','REVENUE',NULL,1,1,0,'2026-01-01T00:00:00',0,'',NULL)");
        // A table holding ONLY another company's rows: must not be exported.
        // The C2 company itself is seeded so the brands.company_id foreign key
        // (migration 014) holds with ForeignKeys=true; the scenario under test
        // is the export company filter, not an orphaned row.
        Exec(db, "INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code, language_code, is_active, is_deleted, created_at) " +
                 "VALUES ('C2','C2','شركة أخرى','Other Co','SAR','en',1,0,'2026-01-01T00:00:00')");
        Exec(db, "INSERT INTO brands (brand_id, company_id, brand_code, brand_name_ar, brand_name_en) " +
                 "VALUES (1,'C2','BR-C2','علامة شركة أخرى','OtherCo Brand')");
        Exec(db, "INSERT INTO warehouses (warehouse_id, company_id, card_no, warehouse_code, warehouse_name_ar, warehouse_name_en, is_default, is_active, is_deleted) " +
                 "VALUES (1,'C1',1,100,'المستودع الرئيسي','Main Warehouse',1,1,0)");
        // Child table that sorts BEFORE its parent alphabetically
        // (sales_document_lines < sales_documents): the FK-order case.
        Exec(db, "INSERT INTO sales_documents (doc_id, company_id, doc_kind, doc_no, doc_date, currency_code, exchange_rate, subtotal, discount_amount, tax_amount, grand_total, paid_amount, status, created_at, is_deleted, payment_method) " +
                 "VALUES (1,'C1','INV','INV-001','2026-01-15','SAR',1.0,100.00,5.00,14.25,109.25,109.25,'Posted','2026-01-15T10:30:00',0,'Cash')");
        Exec(db, "INSERT INTO sales_document_lines (line_id, doc_id, line_no, description, qty, unit_price, discount_pct, tax_rate, line_subtotal, line_tax, line_total) " +
                 "VALUES (1,1,1,'وصف عربي للبند الأول',2.0,50.00,0.0,15.0,100.00,15.00,115.00)");
        // Posted journal entry, created the only way the triggers allow:
        // draft -> lines -> post.
        // The journal is the invoice's GL companion: linked to the
        // document (source SAL/1/INV-001) and balanced at its total,
        // exactly as posting writes it — a complete company package
        // must carry it (completeness validation refuses posted
        // invoices without GL/ledger/stock companions).
        Exec(db, "UPDATE sales_documents SET journal_doc_no='JV-1' WHERE doc_id=1");
        Exec(db, "INSERT INTO journal_entries (journal_entry_id, company_id, entry_date, description, status, created_by, created_at, currency_code, exchange_rate, fiscal_period_id, document_number, source_doc_type, source_doc_id, source_doc_no) " +
                 "VALUES ('JE-1','C1','2026-01-15','قيد مبيعات افتتاحي',0,'admin','2026-01-15T11:00:00','SAR',1.0,'P2026-01','JV-1','SAL','1','INV-001')");
        Exec(db, "INSERT INTO journal_entry_lines (journal_entry_line_id, journal_entry_id, line_number, account_id, debit, credit, note) " +
                 "VALUES (1,'JE-1',1,'A110',109.25,0,'مدين'),(2,'JE-1',2,'A400',0,109.25,'دائن')");
        Exec(db, "UPDATE journal_entries SET status=1, posted_by='admin', posted_at='2026-01-15T11:05:00' WHERE journal_entry_id='JE-1'");
    }
}
