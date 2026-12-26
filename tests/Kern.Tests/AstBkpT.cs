using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.App;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using ShouTech.Application.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// P1 (migration 179): fixed-asset acquisition/disposal GL posting
/// with reversal guards, backup company_code scoping + secret
/// redaction, and the ZATCA submission claim that makes duplicate
/// clearance impossible. Real migrated SQLite databases throughout.
/// </summary>
public class AssetBackupEInvoiceP1Tests : IDisposable
{
    public void Dispose()
    {
        AppHost.Permissions.Clear();
        AppState.CurrentUser = null;
    }

    private const string Actor = "p1-test";
    private const string CompanyCode = "P1C";

    [Fact]
    public async Task AssetAcquisitionDisposal_PostsGl_AndReversalsGuard()
    {
        using var db = await SeededAsync();
        var repo = new AssetRepository("SQLite", db.ConnectionString);
        var service = new AssetService(repo, _ => true);
        var asset = new FixedAsset
        {
            Code = "FA-P1", Name = "Machine", PurchaseDate = new DateOnly(2026, 1, 1),
            Cost = 1200m, SalvageValue = 0m, UsefulLifeYears = 1,
            DepreciationMethod = DepreciationMethods.StraightLine, Status = AssetStatuses.Active
        };
        await service.SaveAsync(CompanyCode, asset, Actor);

        // Disposal before acquisition is refused: 1102 must carry it.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.DisposeAsync(CompanyCode, asset.Id, new DateOnly(2026, 4, 1), 1000m, "131", Actor));

        // Acquisition: Dr 1102 / Cr 2201 at cost on purchase date.
        var acqNo = await service.PostAcquisitionAsync(CompanyCode, asset.Id, "2201", Actor);
        Assert.False(string.IsNullOrWhiteSpace(acqNo));
        Assert.Equal(1200m, Line(db, "AST-ACQ", "1102").Debit);
        Assert.Equal(1200m, Line(db, "AST-ACQ", "2201").Credit);

        // Second acquisition, cost edit under it, delete under it: refused.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.PostAcquisitionAsync(CompanyCode, asset.Id, "131", Actor));
        asset.Cost = 999m;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SaveAsync(CompanyCode, asset, Actor));
        asset.Cost = 1200m;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.DeleteAsync(CompanyCode, asset.Id, Actor));

        // Permission gate at the service entry.
        var denied = new AssetService(repo, _ => false);
        var deniedEx = await Assert.ThrowsAsync<AppError>(() =>
            denied.DisposeAsync(CompanyCode, asset.Id, new DateOnly(2026, 4, 1), 1000m, "131", Actor));
        Assert.Equal(ErrorCodes.PermissionDenied, deniedEx.Code);

        // Dispose 2026-04-01: accumulated 300 (3 months), book 900,
        // proceeds 1000 -> gain 100 on 307. Depreciation increment
        // posts inside the same transaction.
        var dispNo = await service.DisposeAsync(
            CompanyCode, asset.Id, new DateOnly(2026, 4, 1), 1000m, "131", Actor);
        Assert.False(string.IsNullOrWhiteSpace(dispNo));
        Assert.Equal(300m, Line(db, "AST-DEP", "1190").Credit);
        Assert.Equal(300m, Line(db, "AST-DISP", "1190").Debit);
        Assert.Equal(1000m, Line(db, "AST-DISP", "131").Debit);
        Assert.Equal(100m, Line(db, "AST-DISP", "307").Credit);
        Assert.Equal(1200m, Line(db, "AST-DISP", "1102").Credit);
        var disposed = Assert.Single(await service.GetAllAsync(CompanyCode));
        Assert.Equal(AssetStatuses.Disposed, disposed.Status);
        Assert.Equal(1000m, disposed.DisposalProceeds);

        // Acquisition reversal blocked while disposal stands;
        // depreciation posting blocked while disposed.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ReverseAcquisitionAsync(CompanyCode, asset.Id, "undo", Actor));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.PostDepreciationAsync(CompanyCode, asset.Id, new DateOnly(2026, 5, 1), Actor));

        // Reverse disposal -> Active again, disposal state cleared,
        // depreciation to disposal date stays posted.
        await service.ReverseDisposalAsync(CompanyCode, asset.Id, "sale fell through", Actor);
        var active = Assert.Single(await service.GetAllAsync(CompanyCode));
        Assert.Equal(AssetStatuses.Active, active.Status);
        Assert.Null(active.DisposalJournalId);

        // Acquisition reversal blocked while depreciation stands,
        // then LIFO: reverse depreciation, reverse acquisition.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ReverseAcquisitionAsync(CompanyCode, asset.Id, "undo", Actor));
        await service.ReverseDepreciationAsync(CompanyCode, asset.Id, "undo dep", Actor);
        await service.ReverseAcquisitionAsync(CompanyCode, asset.Id, "wrong asset", Actor);
        var cleared = Assert.Single(await service.GetAllAsync(CompanyCode));
        Assert.Null(cleared.AcquisitionJournalId);

        // Audit trail carries the whole lifecycle.
        foreach (var eventType in new[]
                 {
                     "ASSET_CREATED", "ASSET_ACQUISITION_POSTED", "ASSET_DISPOSED",
                     "ASSET_DISPOSAL_REVERSED", "ASSET_ACQUISITION_REVERSED"
                 })
            Assert.Equal(1m, Scalar(db,
                $"SELECT COUNT(*) FROM security_audit_log WHERE event_type = '{eventType}';"));
    }

    [Fact]
    public async Task AssetAccountsRate_PersistedSchedule_AndPostingUsesOwnAccounts()
    {
        using var db = await SeededAsync();
        // Acquisition posts on the 2023-01-01 purchase date and
        // depreciation as of 2024-01-01; the shared seed defines
        // only fiscal 2026, and GL posting rightly refuses a date
        // with no open fiscal period, so this fixture must define
        // the years it posts into.
        var structure = new AccountingStructureRepository(
            "SQLite", db.ConnectionString);
        await structure.CreateFiscalYearAsync(db.CompanyId, 2023, Actor);
        await structure.CreateFiscalYearAsync(db.CompanyId, 2024, Actor);
        var repo = new AssetRepository("SQLite", db.ConnectionString);
        var service = new AssetService(repo, _ => true);
        var asset = new FixedAsset
        {
            Code = "FA-CAR", Name = "Car", PurchaseDate = new DateOnly(2023, 1, 1),
            Cost = 10000m, SalvageValue = 0m, UsefulLifeYears = 10,
            DepreciationRatePercent = 25m,
            DepreciationMethod = DepreciationMethods.StraightLine, Status = AssetStatuses.Active,
            AssetAccountCode = "1103", AccumulatedAccountCode = "1191", ExpenseAccountCode = "506"
        };
        await service.SaveAsync(CompanyCode, asset, Actor);

        // Persisted calendar schedule: 2023..2026, 2500 each year,
        // accumulated equals cost in 2026 (future years stored).
        var schedule = await service.GetSchedulesAsync(CompanyCode);
        Assert.Equal(new[] { 2023, 2024, 2025, 2026 },
            schedule.Select(r => r.CalendarYear).ToArray());
        Assert.All(schedule, r => Assert.Equal(2500m, r.Depreciation));
        Assert.Equal(10000m, schedule[^1].Accumulated);
        Assert.Equal(4m, Scalar(db,
            "SELECT COUNT(*) FROM fixed_asset_depreciation_schedule"));

        // Acquisition and depreciation post to the asset's own
        // accounts, not the canonical 1102/1190/505.
        await service.PostAcquisitionAsync(CompanyCode, asset.Id, "2201", Actor);
        Assert.Equal(10000m, Line(db, "AST-ACQ", "1103").Debit);
        await service.PostDepreciationAsync(CompanyCode, asset.Id, new DateOnly(2024, 1, 1), Actor);
        Assert.Equal(2500m, Line(db, "AST-DEP", "506").Debit);
        Assert.Equal(2500m, Line(db, "AST-DEP", "1191").Credit);

        // The stored schedule shows the posted allocation per year.
        var afterPost = await service.GetSchedulesAsync(CompanyCode);
        Assert.Equal(2500m, afterPost[0].PostedDepreciation);
        Assert.Equal(0m, afterPost[1].PostedDepreciation);

        // Schedule inputs freeze under live posted depreciation.
        asset.DepreciationRatePercent = 20m;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SaveAsync(CompanyCode, asset, Actor));
    }

    [Fact]
    public async Task BackupExport_CompanyCodeTablesScoped_AndSecretsRedacted()
    {
        var root = Path.Combine(Path.GetTempPath(), "p1-bkp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var srcPath = Path.Combine(root, "src.db");
        var dstPath = Path.Combine(root, "dst.db");
        var pkgPath = Path.Combine(root, "pkg.stei");
        var companyGuid = Guid.NewGuid();
        var otherGuid = Guid.NewGuid();
        var previousUser = AppState.CurrentUser;
        var previousCompany = AppState.CurrentCompanyCode;
        try
        {
            Assert.True((await TstMig.ApplyAllAsync("SQLite", srcPath)).Success);
            Assert.True((await TstMig.ApplyAllAsync("SQLite", dstPath)).Success);
            using (var src = Open(srcPath))
            {
                Exec(src, $"INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code, language_code, is_active, is_deleted, created_at) VALUES ('{companyGuid:D}','C1','C1','C1','SAR','en',1,0,'2026-01-01T00:00:00'),('{otherGuid:D}','C2','C2','C2','SAR','en',1,0,'2026-01-01T00:00:00')");
                // company_code-keyed tax tables for BOTH companies.
                Exec(src, "INSERT INTO company_tax_settings (company_code, country_code, tax_enabled, tax_scheme, registration_number) VALUES ('C1','SA',1,'VAT','300000000000003'),('C2','SA',1,'VAT','310000000000003')");
                Exec(src, "INSERT INTO tax_transactions (company_code, country_code, source_doc_kind, source_doc_id, source_doc_no, line_no, tax_code, tax_type, tax_treatment, tax_rate, taxable_amount, tax_amount, is_recoverable, tax_direction, currency_code, exchange_rate, base_tax_amount) VALUES ('C1','SA','SAL',1,'INV-1',1,'VAT15','VAT','Standard',15,100,15,1,'OUTPUT','SAR',1,15),('C2','SA','SAL',2,'INV-2',1,'VAT15','VAT','Standard',15,200,30,1,'OUTPUT','SAR',1,30)");
                // E-invoice config carrying a secure-store reference.
                Exec(src, $"INSERT INTO einvoice_config (company_id, company_code, country_code, vat_number, environment, enabled, csid_status, cert_ref) VALUES ('{companyGuid:D}','C1','SA','300000000000003','production',1,'production','source-machine-ref'),('{otherGuid:D}','C2','SA','310000000000003','production',1,'production','other-machine-ref')");
                // POS terminal entry-password hash.
                Exec(src, $"INSERT INTO pos_terminals (id, company_id, code, name_en, entry_password_hash, entry_password_salt) VALUES ('T1','{companyGuid:D}','POS1','Till 1','hash-item','salt-item')");
                Exec(src, $"INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name_ar, warehouse_name_en, is_default, is_active, is_deleted) VALUES (1,'C1',100,'Main','Main',1,1,0)");
            }
            using (var dst = Open(dstPath))
                Exec(dst, $"INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code, language_code, is_active, is_deleted, created_at) VALUES ('{companyGuid:D}','C1','C1','C1','SAR','en',1,0,'2026-01-01T00:00:00')");

            AppState.CurrentUser = new UserInfo
            {
                Id = "u1", Username = "admin", FullName = "Admin",
                CompanyId = companyGuid.ToString("D")
            };
            AppState.SetCompany("C1", "C1", "C1");
            AppHost.Permissions.GrantAllCatalogPermissions("u1");

            PointAppAt(srcPath);
            var export = await SteiSvc.ExportAsync(pkgPath, "password123");
            Assert.True(export.Success, export.Message);

            // Manifest names the redacted secret columns.
            using (var zip = ZipFile.OpenRead(pkgPath))
            {
                var entry = zip.GetEntry("manifest.json")!;
                using var reader = new StreamReader(entry.Open());
                var manifest = await reader.ReadToEndAsync();
                Assert.Contains("einvoice_config.cert_ref", manifest);
                Assert.Contains("pos_terminals.entry_password_hash", manifest);
            }

            PointAppAt(dstPath);
            var import = await SteiSvc.ImportAsync(pkgPath, "password123", simulation: false);
            Assert.True(import.Success, import.Message + " | " + string.Join(" ; ", import.Errors));

            using var check = Open(dstPath);
            // Only C1 tax rows landed.
            Assert.Equal("1", Text(check, "SELECT CAST(COUNT(*) AS TEXT) FROM company_tax_settings"));
            Assert.Equal("C1", Text(check, "SELECT company_code FROM company_tax_settings"));
            Assert.Equal("1", Text(check, "SELECT CAST(COUNT(*) AS TEXT) FROM tax_transactions"));
            Assert.Equal("C1", Text(check, "SELECT company_code FROM tax_transactions"));
            // Only C1 e-invoice config, cert reference redacted.
            Assert.Equal("1", Text(check, "SELECT CAST(COUNT(*) AS TEXT) FROM einvoice_config"));
            Assert.Equal("", Text(check, "SELECT cert_ref FROM einvoice_config"));
            // Entry-password item redacted.
            Assert.Equal("", Text(check, "SELECT entry_password_hash FROM pos_terminals WHERE id='T1'"));
            Assert.Equal("", Text(check, "SELECT entry_password_salt FROM pos_terminals WHERE id='T1'"));
        }
        finally
        {
            AppHost.Permissions.Clear();
            AppState.CurrentUser = previousUser;
            AppState.CurrentCompanyCode = previousCompany;
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(root, recursive: true); }
            catch (Exception ex) { Console.WriteLine($"Temp cleanup failed: {ex.Message}"); }
        }
    }

    [Fact]
    public async Task ZatcaSubmit_ClaimBlocksDuplicate_AndUnknownOutcomeStaysClaimed()
    {
        using var db = await SeededAsync();
        PointAppAt(db.DbPath);
        AppState.CurrentUser = new UserInfo
        {
            Id = Actor, Username = Actor, FullName = Actor,
            CompanyId = db.CompanyId.ToString("D")
        };
        AppState.SetCompany(CompanyCode, "P1 Co", "P1 Co");
        AppHost.Permissions.GrantAllCatalogPermissions(Actor);
        var previousSecrets = EinvSvc.Secrets;
        var previousTransport = EinvSvc.TransportOverride;
        var transport = new CountingTransport();
        try
        {
            EinvSvc.Secrets = new FakeSecrets();
            EinvSvc.TransportOverride = transport;
            EinvSvc.SaveConfig(new EinvConfig("SA", "300000000000003", "P1 Co",
                "King Fahd Road", "1234", "Al Olaya", "Riyadh", "12345",
                "sandbox", true, "compliance", "template"), Actor);

            var first = SeedSubmission(db, docId: 1, docNo: "SAL-1");
            var sibling = SeedSubmission(db, docId: 1, docNo: "SAL-1");
            transport.NextResponse = """{"clearanceStatus":"CLEARED"}""";
            var cleared = await EinvSvc.SubmitSaudiAsync(first, Actor);
            Assert.Equal("cleared", cleared.Status);
            Assert.Equal(1, transport.Calls);

            // Same record again and the sibling record for the same
            // document: both refused before any HTTP call.
            await Assert.ThrowsAsync<AppError>(() => EinvSvc.SubmitSaudiAsync(first, Actor));
            var siblingEx = await Assert.ThrowsAsync<AppError>(() =>
                EinvSvc.SubmitSaudiAsync(sibling, Actor));
            Assert.Equal(ErrorCodes.EinvoiceAlreadySubmitted, siblingEx.Code);
            Assert.Equal(1, transport.Calls);

            // Transport failure after the claim: outcome unknown, the
            // record stays 'submitted' and a retry is refused instead
            // of risking a second clearance.
            var second = SeedSubmission(db, docId: 2, docNo: "SAL-2");
            transport.FailNext = true;
            await Assert.ThrowsAsync<AppError>(() => EinvSvc.SubmitSaudiAsync(second, Actor));
            Assert.Equal("submitted", EinvSvc.GetRecord(second)!.Status);
            var retryEx = await Assert.ThrowsAsync<AppError>(() =>
                EinvSvc.SubmitSaudiAsync(second, Actor));
            Assert.Equal(ErrorCodes.EinvoiceAlreadySubmitted, retryEx.Code);
            Assert.Equal(2, transport.Calls);

            foreach (var eventType in new[]
                     {
                         "EINVOICE_CONFIG_SAVED", "EINVOICE_SUBMIT_CLAIMED",
                         "EINVOICE_SUBMITTED", "EINVOICE_OUTCOME_UNKNOWN"
                     })
                Assert.True(Scalar(db,
                    $"SELECT COUNT(*) FROM security_audit_log WHERE event_type = '{eventType}';") >= 1,
                    eventType);
        }
        finally
        {
            EinvSvc.Secrets = previousSecrets;
            EinvSvc.TransportOverride = previousTransport;
            AppHost.Permissions.Clear();
        }
    }

    // ------------------------------------------------------------ helpers

    private sealed class TestDb : IDisposable
    {
        public required string Root { get; init; }
        public required string DbPath { get; init; }
        public required Guid CompanyId { get; init; }
        public string ConnectionString => $"Data Source={DbPath};";
        public void Dispose()
        {
            AppState.ClearCompany();
            SqliteConnection.ClearAllPools();
            Directory.Delete(Root, recursive: true);
        }
    }

    private static async Task<TestDb> SeededAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "p1-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "p1.db");
        var companyId = Guid.NewGuid();
        var migration = await TstMig.ApplyAllAsync("SQLite", dbPath);
        Assert.True(migration.Success, migration.Message);
        PointAppAt(dbPath);
        AppState.SetCompany(CompanyCode, "P1 Co", "P1 Co");
        using (var connection = Open(dbPath))
        {
            Exec(connection,
                $"INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code) VALUES ('{companyId:D}', '{CompanyCode}', 'P1 Co', 'P1 Co', 'SAR')");
            foreach (var (code, name, type) in new[]
                     {
                         ("131", "Cash", "ASSET"), ("1102", "Fixed Assets", "ASSET"),
                         ("1190", "Accumulated Depreciation", "ASSET"),
                         ("2201", "Payable", "LIABILITY"), ("307", "Gain on Disposal", "REVENUE"),
                         ("306", "Other Income", "REVENUE"), ("505", "Depreciation Expense", "EXPENSE"),
                         ("1103", "Vehicles", "ASSET"), ("1191", "Accumulated Depreciation Vehicles", "ASSET"),
                         ("506", "Vehicle Depreciation Expense", "EXPENSE"),
                         ("518", "Miscellaneous Expenses", "EXPENSE")
                     })
                Exec(connection,
                    $"INSERT INTO chart_of_accounts (account_id, company_id, account_code, account_name, account_type, is_postable, is_active, is_deleted) VALUES ('{Guid.NewGuid():D}', '{companyId:D}', '{code}', '{name}', '{type}', 1, 1, 0)");
            // Business buyer + posted sales documents for the claim test.
            Exec(connection,
                $"INSERT INTO parties (id, company_id, code, kind, name_en, tax_no, commercial_reg_no, address, is_deleted) VALUES ('{Guid.NewGuid():D}', '{CompanyCode}', 'CUS-1', 'C', 'Buyer Co', '310000000000003', '1010000002', 'Olaya Street', 0)");
            foreach (var docId in new[] { 1, 2 })
                Exec(connection,
                    $"INSERT INTO sales_documents (doc_id, company_id, doc_kind, doc_no, doc_date, party_code, party_name, currency_code, exchange_rate, subtotal, discount_amount, tax_amount, grand_total, paid_amount, status, created_at, is_deleted, payment_method) VALUES ({docId}, '{CompanyCode}', 'SAL', 'SAL-{docId}', '2026-03-10', 'CUS-1', 'Buyer Co', 'SAR', 1, 1000, 0, 150, 1150, 0, 'Posted', '2026-03-10T10:00:00', 0, 'Credit')");
        }
        var structure = new AccountingStructureRepository("SQLite", $"Data Source={dbPath};");
        await structure.CreateFiscalYearAsync(companyId, 2026, Actor);
        return new TestDb { Root = root, DbPath = dbPath, CompanyId = companyId };
    }

    private static long SeedSubmission(TestDb db, long docId, string docNo)
    {
        using var connection = Open(db.DbPath);
        Exec(connection,
            $"INSERT INTO einvoice_submissions (company_id, doc_kind, doc_id, doc_no, country_code, environment, invoice_uuid, invoice_hash, icv, qr_payload, xml_text, status, created_by) VALUES ('{db.CompanyId:D}', 'SAL', {docId}, '{docNo}', 'SA', 'sandbox', '{Guid.NewGuid():D}', 'hash', {docId}, '', '<Invoice/>', 'validated', '{Actor}')");
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT last_insert_rowid();";
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static (decimal Debit, decimal Credit) Line(TestDb db, string sourceType, string accountCode)
    {
        using var connection = Open(db.DbPath);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT l.debit, l.credit FROM journal_entry_lines l
            JOIN journal_entries e ON e.journal_entry_id = l.journal_entry_id
            JOIN chart_of_accounts a ON a.account_id = l.account_id
            WHERE e.source_doc_type = $type AND e.status = 1
              AND e.reversal_of_entry_id IS NULL AND a.account_code = $code;
            """;
        cmd.Parameters.AddWithValue("$type", sourceType);
        cmd.Parameters.AddWithValue("$code", accountCode);
        using var reader = cmd.ExecuteReader();
        Assert.True(reader.Read(), $"{sourceType}/{accountCode} line missing");
        return (Convert.ToDecimal(reader.GetValue(0), CultureInfo.InvariantCulture),
                Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture));
    }

    private static decimal Scalar(TestDb db, string sql)
    {
        using var connection = Open(db.DbPath);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToDecimal(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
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

    private static string Text(SqliteConnection db, string sql)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToString(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) ?? "";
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

    private sealed class FakeSecrets : IEinvSecretStore
    {
        public X509Certificate2? LoadCertificate(string certRef) => null;
        public (string Token, string Secret)? LoadCsid(string certRef)
            => ("template-token", "template-secret");
        public void SavePrivateKey(string certRef, byte[] pkcs8) { }
        public byte[]? LoadPrivateKey(string certRef) => null;
        public void SaveCertificate(string certRef, byte[] pfx) { }
        public void SaveCsid(string certRef, string token, string secret) { }
    }

    private sealed class CountingTransport : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string NextResponse { get; set; } = "{}";
        public bool FailNext { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            if (FailNext)
            {
                FailNext = false;
                throw new HttpRequestException("simulated transport failure");
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(NextResponse, Encoding.UTF8, "application/json")
            });
        }
    }
}
