using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.App;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using ShouTech.Domain;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Fix Phase Step 10 — data-exchange safety facts (sweep DX-01..DX-06):
///   * the dataset catalog resolves ONLY to real, company-scoped tables;
///   * imports are gated on DATA.IMPORT in the service layer (DATA-4004)
///     and leave a durable security-audit row;
///   * an Excel import never overwrites live balances (balance columns
///     are stripped and reported), balance datasets refuse spreadsheet
///     import (DATA-4005) and document datasets refuse it too (DATA-4006);
///   * a single-table .stei dataset import of transactional/balance
///     data is refused (DATA-4007) — it would bypass the posting
///     engines — while a master-data package imports with its
///     engine-owned balance columns stripped;
///   * a pre-unification STEI package carrying a dropped legacy table
///     (accounts) imports WITHOUT recreating that table.
/// Execution requires Windows (net8.0-windows test host, DPAPI signing
/// key); the same scenarios are verified headlessly on any OS by the
/// Step 10 harness described in docs/FIX_PHASE_STEP1.md.
/// </summary>
public class DataExchangeStep10Tests : IDisposable
{
    // xUnit creates one instance per test: never leak the signed-in
    // user (with cleared permissions) into the next test class.
    public void Dispose()
    {
        AppHost.Permissions.Clear();
        AppState.CurrentUser = null;
    }

    private const string CompanyCode = "C1";
    private const string CompanyGuid = "11111111-1111-1111-1111-111111111111";

    // ------------------------------------------------------------ catalog

    [Fact]
    public async Task Catalog_EverySeed_ResolvesToARealCompanyScopedTable()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        try
        {
            var catalogField = typeof(DataExportSvc).GetField("Catalog", BindingFlags.Static | BindingFlags.NonPublic)!;
            var seeds = ((IEnumerable)catalogField.GetValue(null)!).Cast<object>().ToList();
            Assert.Equal(37, seeds.Count);

            foreach (var seed in seeds)
            {
                var key = (string)seed.GetType().GetProperty("Key")!.GetValue(seed)!;
                var candidates = (string[])seed.GetType().GetProperty("TableCandidates")!.GetValue(seed)!;
                var table = candidates.FirstOrDefault(c => db.TableExists(c));
                Assert.True(table != null, $"Dataset '{key}' resolves to no real table.");
                var columns = db.Columns(table!);
                var scoped = columns.Contains("company_id")
                    || table == "companies"
                    || new[] { "sales_document_lines", "purchase_document_lines", "journal_entry_lines", "mfg_order_lines" }.Contains(table);
                Assert.True(scoped, $"Dataset '{key}' -> '{table}' has no company scope.");
            }
        }
        finally { AppHost.Permissions.Clear(); }
    }

    [Fact]
    public async Task ProductClassExport_UsesOneLanguageNeutralNameColumn()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndItem(db);
        var columns = db.Columns("item_classes");
        Assert.Contains("name", columns);
        Assert.DoesNotContain("class_name_ar", columns);
        Assert.DoesNotContain("class_name_en", columns);

        db.Exec($"INSERT INTO item_classes (class_id, company_id, class_code, name, class_level, is_active, is_deleted, created_at) VALUES ('CAT-1', '{CompanyGuid}', 'CAT-01', 'Fasteners', 1, 1, 0, '2026-01-01T00:00:00')");
        AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
        AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co");

        var option = new DataExportOption("ProductClasses", "Product classes", "item_classes");
        var model = await DataExportSvc.BuildExportModelAsync(
            option, CompanyCode, "Step10 Co", "admin");

        var nameColumn = Assert.Single(model.Columns, column =>
            column.HeaderTextKey.Equals("name", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(model.Columns, column =>
            column.HeaderTextKey.Equals("class_name_ar", StringComparison.OrdinalIgnoreCase) ||
            column.HeaderTextKey.Equals("class_name_en", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("Fasteners", model.Rows.Single()[nameColumn.Key]?.ToString());
    }

    // ------------------------------------------------------------ gating

    [Fact]
    public async Task Import_WithoutDataImportPermission_IsRefusedWithData4004_AndWritesNothing()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndItem(db);
        var xlsx = WriteWorkbook(db.Root,
            ["item_id", "company_id", "code", "name"],
            [[1L, CompanyCode, "MAT-1", "Renamed"]]);
        var option = new DataExportOption("Products", "Product cards and directory", "items");
        try
        {
            AppHost.Permissions.Clear();
            AppState.CurrentUser = new UserInfo { Id = "u1", Username = "limited", CompanyId = CompanyCode };
            AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co");

            var ex = await Assert.ThrowsAsync<AppError>(() =>
                DataExportSvc.ImportExcelAsync(xlsx, option, CompanyCode));
            Assert.Equal(ErrorCodes.ImportPermissionDenied, ex.Code);
            Assert.Equal("Widget", db.Scalar("SELECT name FROM items WHERE item_id = 1"));
            Assert.True(db.ScalarLong("SELECT COUNT(*) FROM security_audit_log WHERE event_type = 'DATA_IMPORT_DENIED'") >= 1);
        }
        finally { AppHost.Permissions.Clear(); }
    }

    [Fact]
    public async Task Import_WithPermission_WritesAuditRowWithCounts()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndItem(db);
        var xlsx = WriteWorkbook(db.Root,
            ["item_id", "company_id", "code", "name"],
            [[1L, CompanyCode, "MAT-1", "Renamed"]]);
        var option = new DataExportOption("Products", "Product cards and directory", "items");
        try
        {
            AppHost.Permissions.GrantAllCatalogPermissions("u1");
            AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
            AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co");

            var result = await DataExportSvc.ImportExcelAsync(xlsx, option, CompanyCode);
            Assert.Equal(1, result.UpsertedRows);
            Assert.Equal("Renamed", db.Scalar("SELECT name FROM items WHERE item_id = 1"));
            var details = db.Scalar("SELECT details FROM security_audit_log WHERE event_type = 'DATA_IMPORT' ORDER BY security_audit_id DESC LIMIT 1");
            Assert.Contains("dataset=Products", details);
            Assert.Contains("upserted=1", details);
        }
        finally { AppHost.Permissions.Clear(); }
    }


    [Fact]
    public async Task PdfImport_PlainAndEncrypted_RoundTripWithPreviewTable()
    {
        // Owner design 2026-12-23: DatWin PDF carries an embedded
        // data payload; check previews its columns/rows, import
        // reads the payload (never scrapes pages). Encrypted PDF
        // needs its password; wrong password is refused.
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndItem(db);
        var option = new DataExportOption("Items", "Item cards", "items");
        try
        {
            AppHost.Permissions.GrantAllCatalogPermissions("u1");
            AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
            AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co");
            var model = await DataExportSvc.BuildExportModelAsync(
                option, CompanyCode, "Step10 Co", "admin");
            // 1x1 JPEG page; the payload rides as PDF attachment.
            var jpeg = Convert.FromBase64String(
                "/9j/4AAQSkZJRgABAQEASABIAAD/2wBDAP//////////////////////////////////////////////////////////////////////////////////////2wBDAf//////////////////////////////////////////////////////////////////////////////////////wAARCAABAAEDASIAAhEBAxEB/8QAFAABAAAAAAAAAAAAAAAAAAAACf/EABQQAQAAAAAAAAAAAAAAAAAAAAD/xAAUAQEAAAAAAAAAAAAAAAAAAAAA/8QAFBEBAAAAAAAAAAAAAAAAAAAAAP/aAAwDAQACEQMRAD8AvwH/2Q==");

            var plainPath = Path.Combine(db.Root, "items.pdf");
            await File.WriteAllBytesAsync(plainPath, PdfWrt.WriteBytes(
                [jpeg], 595, 842,
                (DataExportSvc.PdfPayloadAttachmentName,
                 DataExportSvc.CreatePdfPayload(option, model, null))));
            Assert.True(DataExportSvc.TryReadPdfPayloadInfo(plainPath, out var plainEnc));
            Assert.False(plainEnc);
            var preview = await DataExportSvc.PreviewPdfAsync(plainPath, option, null);
            Assert.True(preview.IsValid);
            Assert.NotEmpty(preview.PreviewHeaders);
            Assert.NotEmpty(preview.PreviewRows);
            var imported = await DataExportSvc.ImportPdfAsync(
                plainPath, option, CompanyCode, null);
            Assert.Equal(model.Rows.Count, imported.UpsertedRows);

            var encPath = Path.Combine(db.Root, "items-encrypted.pdf");
            await File.WriteAllBytesAsync(encPath, PdfWrt.WriteBytes(
                [jpeg], 595, 842,
                (DataExportSvc.PdfPayloadAttachmentName,
                 DataExportSvc.CreatePdfPayload(option, model, "password123"))));
            Assert.True(DataExportSvc.TryReadPdfPayloadInfo(encPath, out var enc));
            Assert.True(enc);
            await Assert.ThrowsAsync<InvalidDataException>(
                () => DataExportSvc.PreviewPdfAsync(encPath, option, "wrong-password"));
            var encPreview = await DataExportSvc.PreviewPdfAsync(encPath, option, "password123");
            Assert.True(encPreview.IsValid);
            var encImported = await DataExportSvc.ImportPdfAsync(
                encPath, option, CompanyCode, "password123");
            Assert.Equal(model.Rows.Count, encImported.UpsertedRows);

            // A foreign PDF without the payload is refused by check.
            var foreignPath = Path.Combine(db.Root, "foreign.pdf");
            await File.WriteAllBytesAsync(foreignPath, PdfWrt.WriteBytes([jpeg], 595, 842));
            Assert.False(DataExportSvc.TryReadPdfPayloadInfo(foreignPath, out _));
            await Assert.ThrowsAsync<InvalidDataException>(
                () => DataExportSvc.PreviewPdfAsync(foreignPath, option, null));
        }
        finally { AppHost.Permissions.Clear(); }
    }

    [Fact]
    public async Task ExcelImport_UsesOneItemNameField()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndItem(db);
        var xlsx = WriteWorkbook(db.Root,
            ["item_id", "company_id", "code", "name"],
            [[1L, CompanyCode, "MAT-1", "Item in user language"]]);
        var option = new DataExportOption("Products", "Product cards and directory", "items");
        try
        {
            AppHost.Permissions.GrantAllCatalogPermissions("u1");
            AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
            AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co");

            var result = await DataExportSvc.ImportExcelAsync(xlsx, option, CompanyCode);
            Assert.Equal(1, result.UpsertedRows);
            Assert.Equal("Item in user language", db.Scalar("SELECT name FROM items WHERE item_id = 1"));

        }
        finally { AppHost.Permissions.Clear(); }
    }

    [Fact]
    public void ExcelImport_ResolvesLocalizedHeadersFromTrustedWorkbookIdentity()
    {
        var resolver = typeof(DataExportSvc).GetMethod(
            "ResolveImportField", BindingFlags.Static | BindingFlags.NonPublic)!;
        var headers = new[] { "رقم الصنف", "اسم الصنف", "المجموعة" };
        var fields = new[] { "code", "name", "group_code" };

        Assert.Equal("code", resolver.Invoke(null, ["رقم الصنف", headers, fields, "items"]));
        Assert.Equal("name", resolver.Invoke(null, ["اسم الصنف", headers, fields, "items"]));
        Assert.Equal("group_code", resolver.Invoke(null, ["المجموعة", headers, fields, "items"]));
        Assert.Equal("name", resolver.Invoke(null, ["Name", headers, fields, "items"]));
    }

    [Fact]
    public async Task ExcelImport_ItemCardExportLabels_ImportWithoutHiddenIdentityMarker()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndItem(db);
        var xlsx = WriteWorkbook(db.Root,
            [
                "Name", "Item No", "Cls Id", "Items Group Code", "Item Type",
                "Category", "Brand", "Model", "Color", "Size Spec",
                "Manufacturer", "Origin Country", "Source", "Alt Code", "Gtin",
                "Supplier Code", "Abc Class", "Status", "Is Stocked", "Is Purchased",
                "Shelf Bin", "My Own Notes"
            ],
            [[
                "Updated Widget", "MAT-1", 1L, "GRP-01", "Stock",
                "CAT-01", "Brand A", "Model X", "Blue", "10x20",
                "Maker", "KW", "Local", "ALT-1", "1234567890123",
                "SUP-01", "A", "Active", true, true, "B-7", "free text"
            ]]);
        var option = new DataExportOption("Products", "Product cards and directory", "items");
        try
        {
            AppHost.Permissions.GrantAllCatalogPermissions("u1");
            AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
            AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co");

            var preview = await DataExportSvc.PreviewExcelAsync(xlsx, option);
            Assert.Contains("item_id", preview.MatchedColumns);
            Assert.Contains("code", preview.MatchedColumns);
            // Pre-import check vs database columns: extra column
            // with a database place, unknown reported, valid file.
            Assert.True(preview.IsValid);
            Assert.Contains("shelf_bin", preview.MatchedColumns);
            Assert.Contains("My Own Notes", preview.SkippedColumns);
            Assert.Empty(preview.MissingRequired);

            var result = await DataExportSvc.ImportExcelAsync(xlsx, option, CompanyCode);
            Assert.Equal(1, result.UpsertedRows);
            Assert.Equal("Updated Widget", db.Scalar("SELECT name FROM items WHERE item_id = 1"));
            Assert.Equal("GRP-01", db.Scalar("SELECT group_code FROM items WHERE item_id = 1"));
            Assert.Equal("Stock", db.Scalar("SELECT item_type FROM items WHERE item_id = 1"));
            Assert.Equal("CAT-01", db.Scalar("SELECT class_code FROM items WHERE item_id = 1"));
            Assert.Equal("Brand A", db.Scalar("SELECT brand FROM items WHERE item_id = 1"));
            Assert.Equal("Model X", db.Scalar("SELECT model FROM items WHERE item_id = 1"));
            Assert.Equal("Blue", db.Scalar("SELECT color FROM items WHERE item_id = 1"));
            Assert.Equal("10x20", db.Scalar("SELECT size_spec FROM items WHERE item_id = 1"));
            Assert.Equal("Maker", db.Scalar("SELECT manufacturer FROM items WHERE item_id = 1"));
            Assert.Equal("KW", db.Scalar("SELECT origin_country FROM items WHERE item_id = 1"));
            Assert.Equal("Local", db.Scalar("SELECT source FROM items WHERE item_id = 1"));
            Assert.Equal("ALT-1", db.Scalar("SELECT alt_code FROM items WHERE item_id = 1"));
            Assert.Equal("1234567890123", db.Scalar("SELECT gtin FROM items WHERE item_id = 1"));
            Assert.Equal("SUP-01", db.Scalar("SELECT supplier_code FROM items WHERE item_id = 1"));
            Assert.Equal("A", db.Scalar("SELECT abc_class FROM items WHERE item_id = 1"));
            Assert.Equal("Active", db.Scalar("SELECT status FROM items WHERE item_id = 1"));
            Assert.Equal("1", db.Scalar("SELECT CAST(is_stocked AS TEXT) FROM items WHERE item_id = 1"));
            Assert.Equal("1", db.Scalar("SELECT CAST(is_purchased AS TEXT) FROM items WHERE item_id = 1"));
            // Added column with a database home imports into its
            // field; unknown column is reported, not silent.
            Assert.Equal("B-7", db.Scalar("SELECT shelf_bin FROM items WHERE item_id = 1"));
            Assert.Contains("My Own Notes", result.SkippedColumns);
        }
        finally { AppHost.Permissions.Clear(); }
    }

    [Fact]
    public void ExportHeaderLabel_MatchesOwnerSampleFormat()
    {
        var label = typeof(DataExportSvc).GetMethod(
            "ExportHeaderLabel", BindingFlags.Static | BindingFlags.NonPublic)!;
        Assert.Equal("Cls Id", label.Invoke(null, ["item_id"]));
        Assert.Equal("Item No", label.Invoke(null, ["code"]));
        Assert.Equal("Name", label.Invoke(null, ["name"]));
        Assert.Equal("Items Group Code", label.Invoke(null, ["group_code"]));
        Assert.Equal("Item Type", label.Invoke(null, ["item_type"]));
        Assert.Equal("Class", label.Invoke(null, ["class_code"]));
        Assert.Equal("Unit1", label.Invoke(null, ["unit1"]));
        Assert.Equal("Unit1 Factor", label.Invoke(null, ["unit1_factor"]));
        Assert.Equal("Unit20 Barcode", label.Invoke(null, ["unit20_barcode"]));
        Assert.Equal("Price Wholesale", label.Invoke(null, ["price_wholesale"]));
    }

    /// <summary>
    /// Owner defect 2026-12-18: importing ShouTech_Items_*.xlsx
    /// (snake_case head + Title Case tail, class_code 1/2/3) left
    /// the items directory flat — no class folders — because the
    /// import stored the class values verbatim without creating
    /// the class cards the directories group by. The import must
    /// create/link the classes, a name value must do likewise,
    /// re-import must not duplicate them, and the export sheet
    /// must carry uniform English Title-Case headers.
    /// </summary>
    [Fact]
    public async Task ExcelImport_ClassCodes_CreateClasses_ItemsGroupedUnderFolders()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndItem(db);
        var headers = new[]
        {
            "item_id", "code", "name", "item_type", "class_code", "brand",
            "unit1", "unit1_factor", "unit1_barcode", "unit1_usage",
            "price_retail", "Price Currency", "Qty On Hand",
            "Description", "allow_sale"
        };
        object?[] Row(long id, string code, string name, object cls) =>
            [id, code, name, "Stock", cls, "Lenovo", "PCS", 1L,
             "628200010001", "Sale", 2430m, "KWD", 0L, name, true];
        var xlsx = WriteWorkbook(db.Root, headers,
        [
            Row(101, "10001", "Laptop Lenovo C230", 1L),
            Row(102, "10002", "Laptop Lenovo T14", "1"),
            Row(103, "10003", "Phone A", 2L),
            Row(104, "10004", "Phone B", 2L),
            Row(105, "10005", "Tablet A", 3L),
            Row(106, "10006", "Tablet B", 3L)
        ]);
        var option = new DataExportOption("Items", "Item cards and directory", "items");
        try
        {
            AppHost.Permissions.GrantAllCatalogPermissions("u1");
            AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
            AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co");

            var result = await DataExportSvc.ImportExcelAsync(xlsx, option, CompanyCode);
            Assert.Equal(6, result.UpsertedRows);

            // Classes 1/2/3 now exist as canonical class cards.
            Assert.Equal("1,2,3", db.Scalar(
                "SELECT GROUP_CONCAT(group_code, ',') FROM (SELECT group_code FROM item_groups " +
                $"WHERE company_id = '{CompanyCode}' AND kind = 'class' AND COALESCE(is_deleted,0) = 0 " +
                "ORDER BY CAST(group_code AS INTEGER))"));
            // Items are linked by class code.
            Assert.Equal("1,1,2,2,3,3", db.Scalar(
                "SELECT GROUP_CONCAT(class_code, ',') FROM (SELECT class_code FROM items " +
                "WHERE item_id BETWEEN 101 AND 106 ORDER BY item_id)"));
            // The directory grouping (class folder -> its items,
            // ascending) returns the 3 classes with their items.
            Assert.Equal("1:2,2:2,3:2", db.Scalar(
                "SELECT GROUP_CONCAT(x, ',') FROM (SELECT g.group_code || ':' || COUNT(i.item_id) AS x " +
                "FROM item_groups g JOIN items i ON i.company_id = g.company_id " +
                "AND i.class_code = g.group_code AND COALESCE(i.is_deleted,0) = 0 " +
                $"WHERE g.company_id = '{CompanyCode}' AND g.kind = 'class' " +
                "AND COALESCE(g.is_deleted,0) = 0 GROUP BY g.group_code " +
                "ORDER BY CAST(g.group_code AS INTEGER))"));

            // Re-importing the same file finds the classes again.
            await DataExportSvc.ImportExcelAsync(xlsx, option, CompanyCode);
            Assert.Equal(3, db.ScalarLong(
                "SELECT COUNT(*) FROM item_groups WHERE company_id = '" + CompanyCode +
                "' AND kind = 'class' AND COALESCE(is_deleted,0) = 0"));

            // A class NAME value creates/finds its class likewise.
            var byName = WriteWorkbook(db.Root,
                ["Cls Id", "Item No", "Name", "Items Group Code", "Class", "Unit1", "Unit1 Factor"],
                [[107L, "10007", "Laptop HP", null, "laptop", "PCS", 1L],
                 [108L, "10008", "Laptop Dell", null, "laptop", "PCS", 1L]]);
            await DataExportSvc.ImportExcelAsync(byName, option, CompanyCode);
            Assert.Equal("4", db.Scalar(
                "SELECT group_code FROM item_groups WHERE company_id = '" + CompanyCode +
                "' AND kind = 'class' AND group_name = 'laptop'"));
            Assert.Equal("4,4", db.Scalar(
                "SELECT GROUP_CONCAT(class_code, ',') FROM (SELECT class_code FROM items " +
                "WHERE item_id IN (107, 108) ORDER BY item_id)"));

            // Export: uniform Man Title-Case headers on the actual
            // sheet (no snake_case mix), dynamic unit columns kept.
            var model = await DataExportSvc.BuildExportModelAsync(
                option, CompanyCode, "Step10 Co", "admin");
            var labels = model.Columns.Select(c => model.Translate(c.HeaderTextKey)).ToList();
            Assert.DoesNotContain(labels, h => h.Contains('_'));
            Assert.Contains("Cls Id", labels);
            Assert.Contains("Item No", labels);
            Assert.Contains("Class", labels);
            Assert.Contains("Unit1", labels);
            Assert.Contains("Unit1 Factor", labels);
            using var zip = new ZipArchive(
                new MemoryStream(XptServ.RenderExcelBytes(model)), ZipArchiveMode.Read);
            var sheetEntry = zip.GetEntry("xl/worksheets/sheet1.xml")!;
            using var reader = new StreamReader(sheetEntry.Open());
            var sheetXml = reader.ReadToEnd();
            Assert.Contains("Cls Id", sheetXml);
            Assert.Contains("Unit1 Factor", sheetXml);
            Assert.DoesNotContain("item_id", sheetXml);
            Assert.DoesNotContain("class_code", sheetXml);
            Assert.DoesNotContain("unit1_factor", sheetXml);
        }
        finally { AppHost.Permissions.Clear(); }
    }

    [Theory]
    [InlineData("is_stocked")]
    [InlineData("is_purchased")]
    [InlineData("has_expiry")]
    [InlineData("allow_negative")]
    [InlineData("price_includes_tax")]
    public void ExcelImport_SqliteBooleanColumns_AreMappedAsBoolean(string columnName)
    {
        var resolver = typeof(DataExportSvc).GetMethod(
            "IsBooleanColumnName", BindingFlags.Static | BindingFlags.NonPublic)!;

        Assert.True((bool)resolver.Invoke(null, [columnName])!);
    }

    [Fact]
    public void ExcelImport_DeclaredDecimalStorageType_RemainsFractional()
    {
        var map = typeof(DataExportSvc).GetMethod("MapStorageType", BindingFlags.Static | BindingFlags.NonPublic)!;
        Assert.Equal("FractionalNumber", map.Invoke(null, ["REAL"]));
        Assert.Equal("FractionalNumber", map.Invoke(null, ["NUMERIC(18,6)"]));
        Assert.Equal("FractionalNumber", map.Invoke(null, ["DECIMAL(18,6)"]));
        Assert.Equal("WholeNumber", map.Invoke(null, ["INTEGER"]));
    }

    [Fact]
    public void ExcelImport_DecimalParser_AcceptsSixPlacesAndRejectsExcessPrecision()
    {
        var parse = typeof(DataExportSvc).GetMethod("ParseExcelValue", BindingFlags.Static | BindingFlags.NonPublic)!;
        Assert.Equal(1.6m, parse.Invoke(null, ["1.6", "FractionalNumber"]));
        Assert.Equal(1.123456m, parse.Invoke(null, ["1.123456", "FractionalNumber"]));

        // Owner 2026-12-18: float artifacts (2305.7199999999998)
        // normalize by rounding to the field scale, never dead-end.
        Assert.Equal(1.123457m, parse.Invoke(null, ["1.1234567", "FractionalNumber"]));
        Assert.Equal(2305.72m, parse.Invoke(null, ["2305.7199999999998", "FractionalNumber"]));

        var wholeError = Assert.Throws<TargetInvocationException>(() =>
            parse.Invoke(null, ["1.6", "WholeNumber"]));
        Assert.Contains("not a valid whole number", wholeError.InnerException!.Message);
    }

    // ------------------------------------------------------------ balances

    [Fact]
    public async Task ExcelImport_StripsBalanceColumns_LiveBalancesUnchanged()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndItem(db);
        var xlsx = WriteWorkbook(db.Root,
            ["item_id", "company_id", "code", "name", "qty_on_hand", "avg_cost"],
            [[1L, CompanyCode, "MAT-1", "Renamed", 9999L, 999L]]);
        var option = new DataExportOption("Products", "Product cards and directory", "items");
        try
        {
            AppHost.Permissions.GrantAllCatalogPermissions("u1");
            AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
            AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co");

            var result = await DataExportSvc.ImportExcelAsync(xlsx, option, CompanyCode);
            Assert.Contains("qty_on_hand", result.RejectedBalanceColumns);
            Assert.Contains("avg_cost", result.RejectedBalanceColumns);
            Assert.Equal("Renamed", db.Scalar("SELECT name FROM items WHERE item_id = 1"));
            Assert.Equal("50", db.Scalar("SELECT CAST(qty_on_hand AS TEXT) FROM items WHERE item_id = 1"));
            Assert.Equal("10", db.Scalar("SELECT CAST(avg_cost AS TEXT) FROM items WHERE item_id = 1"));
        }
        finally { AppHost.Permissions.Clear(); }
    }

    [Fact]
    public async Task ExcelImport_BalanceDataset_RefusedWithData4005()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndItem(db);
        var xlsx = WriteWorkbook(db.Root,
            ["stock_balance_id", "company_id", "item_id", "warehouse_id", "available_qty"],
            [[1L, CompanyCode, 1L, 1L, 5L]]);
        var option = new DataExportOption("OpeningStock", "Opening stock and balances", "item_stock_balances",
            Policy: DatasetImportPolicy.EngineOwned);
        try
        {
            AppHost.Permissions.GrantAllCatalogPermissions("u1");
            AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
            AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co");

            var ex = await Assert.ThrowsAsync<AppError>(() =>
                DataExportSvc.ImportExcelAsync(xlsx, option, CompanyCode));
            Assert.Equal(ErrorCodes.BalanceImportNotAllowed, ex.Code);
        }
        finally { AppHost.Permissions.Clear(); }
    }

    [Fact]
    public async Task ExcelImport_DocumentDataset_RefusedWithData4006()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndItem(db);
        var xlsx = WriteWorkbook(db.Root,
            ["doc_id", "company_id", "doc_kind", "doc_no"],
            [[7L, CompanyCode, "SAL", "SAL-7"]]);
        var option = new DataExportOption("Sales", "Sales invoices", "sales_documents",
            DataExportFilter.SalesDocuments, Policy: DatasetImportPolicy.PackageOnly);
        try
        {
            AppHost.Permissions.GrantAllCatalogPermissions("u1");
            AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
            AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co");

            var ex = await Assert.ThrowsAsync<AppError>(() =>
                DataExportSvc.ImportExcelAsync(xlsx, option, CompanyCode));
            Assert.Equal(ErrorCodes.DocumentImportRequiresPackage, ex.Code);
            Assert.Equal("0", db.Scalar("SELECT CAST(COUNT(*) AS TEXT) FROM sales_documents"));
        }
        finally { AppHost.Permissions.Clear(); }
    }

    // ------------------------------------------ single-table .stei posting

    [Fact]
    public void Catalog_MasterDatasets_MatchSingleTableAllowlist()
    {
        var catalogField = typeof(DataExportSvc).GetField("Catalog", BindingFlags.Static | BindingFlags.NonPublic)!;
        var seeds = ((IEnumerable)catalogField.GetValue(null)!).Cast<object>().ToList();
        foreach (var seed in seeds)
        {
            var key = (string)seed.GetType().GetProperty("Key")!.GetValue(seed)!;
            var candidates = (string[])seed.GetType().GetProperty("TableCandidates")!.GetValue(seed)!;
            var policy = (DatasetImportPolicy)seed.GetType().GetProperty("Policy")!.GetValue(seed)!;
            foreach (var table in candidates)
                Assert.True(
                    DataExchangeGuard.IsSingleTableImportAllowed(table) == (policy == DatasetImportPolicy.Master),
                    $"Dataset '{key}' -> '{table}' policy {policy} disagrees with the single-table allowlist.");
        }
    }

    [Theory]
    [InlineData("Sales", "sales_documents", DataExportFilter.SalesDocuments)]
    [InlineData("SalesLines", "sales_document_lines", DataExportFilter.SalesLines)]
    [InlineData("Purchases", "purchase_documents", DataExportFilter.PurchaseDocuments)]
    [InlineData("StockMovements", "item_stock_movements", DataExportFilter.None)]
    [InlineData("OpeningStock", "item_stock_balances", DataExportFilter.None)]
    [InlineData("CostLayers", "stock_cost_layers", DataExportFilter.None)]
    [InlineData("ProductionOrders", "mfg_orders", DataExportFilter.None)]
    [InlineData("JournalEntries", "journal_entries", DataExportFilter.None)]
    [InlineData("JournalEntryLines", "journal_entry_lines", DataExportFilter.JournalEntryLines)]
    [InlineData("Cheques", "cheques", DataExportFilter.None)]
    [InlineData("Company", "companies", DataExportFilter.None)]
    public async Task SteiDatasetImport_PostingOwnedDataset_RefusedWithData4007_EvenIfCallerClaimsMaster(
        string key, string table, DataExportFilter filter)
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndItem(db);
        // Policy deliberately left at its Master default: the catalog
        // seed, not the caller, decides. The file does not exist —
        // refusal must happen before the package is even opened.
        var option = new DataExportOption(key, key, table, filter);
        try
        {
            AppHost.Permissions.GrantAllCatalogPermissions("u1");
            AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
            AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co");

            var before = db.Scalar($"SELECT CAST(COUNT(*) AS TEXT) FROM {table}");
            var ex = await Assert.ThrowsAsync<AppError>(() =>
                DataExportSvc.ImportDatasetPackageAsync(
                    Path.Combine(db.Root, "missing.stei"), "password123", option));
            Assert.Equal(ErrorCodes.PostingOwnedDatasetImportNotAllowed, ex.Code);
            Assert.Equal(before, db.Scalar($"SELECT CAST(COUNT(*) AS TEXT) FROM {table}"));
        }
        finally { AppHost.Permissions.Clear(); }
    }

    [Fact]
    public async Task SteiDatasetImport_DirectEngineCall_TransactionalTable_RefusedWithData4007()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndItem(db);
        try
        {
            AppHost.Permissions.GrantAllCatalogPermissions("u1");
            AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
            AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co");

            // Bypassing DataExportSvc entirely must not help, and a
            // simulation must not report that the import would succeed.
            var ex = await Assert.ThrowsAsync<AppError>(() =>
                SteiSvc.ImportDatasetAsync(
                    Path.Combine(db.Root, "missing.stei"), "password123",
                    "JournalEntries", "journal_entries", simulation: true));
            Assert.Equal(ErrorCodes.PostingOwnedDatasetImportNotAllowed, ex.Code);
            Assert.Equal("0", db.Scalar("SELECT CAST(COUNT(*) AS TEXT) FROM journal_entries"));
        }
        finally { AppHost.Permissions.Clear(); }
    }

    [Fact]
    public async Task SteiDatasetExport_PostingOwnedDataset_RefusedWithData4007()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndItem(db);
        try
        {
            AppHost.Permissions.GrantAllCatalogPermissions("u1");
            AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
            AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co");

            var ex = await Assert.ThrowsAsync<AppError>(() =>
                SteiSvc.ExportDatasetAsync(
                    Path.Combine(db.Root, "sales.stei"), "password123",
                    "Sales", "sales_documents",
                    [new Dictionary<string, object?> { ["doc_id"] = 1L }],
                    ["doc_id"]));
            Assert.Equal(ErrorCodes.PostingOwnedDatasetImportNotAllowed, ex.Code);
            Assert.False(File.Exists(Path.Combine(db.Root, "sales.stei")));
        }
        finally { AppHost.Permissions.Clear(); }
    }

    [Fact]
    public async Task SteiDatasetImport_MasterDataset_ImportsWithBalanceColumnsStripped()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndItem(db);
        var pkg = Path.Combine(db.Root, "products.stei");
        try
        {
            AppHost.Permissions.GrantAllCatalogPermissions("u1");
            AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
            AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co");

            var fields = new[] { "item_id", "company_id", "code", "name", "qty_on_hand", "avg_cost", "is_deleted" };
            var rows = new IReadOnlyDictionary<string, object?>[]
            {
                new Dictionary<string, object?>
                {
                    ["item_id"] = 2L, ["company_id"] = CompanyCode,
                    ["code"] = "MAT-2", ["name"] = "Imported Widget",
                    ["qty_on_hand"] = 9999m, ["avg_cost"] = 999m, ["is_deleted"] = 0L
                }
            };
            var exported = await SteiSvc.ExportDatasetAsync(pkg, "password123", "Products", "items", rows, fields);
            Assert.True(exported.Success, exported.Message);

            var option = new DataExportOption("Products", "Product cards and directory", "items");
            var result = await DataExportSvc.ImportDatasetPackageAsync(pkg, "password123", option);
            Assert.True(result.Success, result.Message + " | " + string.Join(" ; ", result.Errors));
            Assert.Equal(1, result.Rows);
            Assert.Contains("qty_on_hand", result.Message);
            Assert.Equal("Imported Widget", db.Scalar("SELECT name FROM items WHERE item_id = 2"));
            // The package claimed 9999 on hand at 999: neither may land.
            // Stock and valuation change only through posted movements.
            Assert.Equal("0", db.Scalar("SELECT CAST(qty_on_hand AS TEXT) FROM items WHERE item_id = 2"));
            Assert.Equal("0", db.Scalar("SELECT CAST(avg_cost AS TEXT) FROM items WHERE item_id = 2"));
            var details = db.Scalar("SELECT details FROM security_audit_log WHERE event_type = 'DATA_IMPORT' ORDER BY security_audit_id DESC LIMIT 1");
            Assert.Contains("strippedEngineColumns", details);
            Assert.Contains("items.qty_on_hand", details);
        }
        finally { AppHost.Permissions.Clear(); }
    }

    // ------------------------------------------------------------ legacy package

    [Fact]
    public async Task SteiImport_LegacyTableInPackage_IsSkipped_NotRecreated()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndItem(db);
        var pkg = Path.Combine(db.Root, "legacy.stei");
        WriteLegacyPackage(pkg);
        try
        {
            AppHost.Permissions.GrantAllCatalogPermissions("u1");
            AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
            AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co");

            var result = await SteiSvc.ImportAsync(pkg, "password123", simulation: false);
            Assert.True(result.Success, result.Message + " | " + string.Join(" ; ", result.Errors));
            Assert.False(db.TableExists("accounts"));
            Assert.Contains("accounts", result.Message);
            Assert.Equal("B1", db.Scalar("SELECT brand_code FROM brands WHERE brand_code = 'B1'"));
            var details = db.Scalar("SELECT details FROM security_audit_log WHERE event_type = 'DATA_IMPORT' ORDER BY security_audit_id DESC LIMIT 1");
            Assert.Contains("legacySkipped", details);
        }
        finally { AppHost.Permissions.Clear(); }
    }

    /// <summary>
    /// Builds a genuine STEI container (real SteiCrypto, real signing
    /// key) whose payload carries the dropped legacy `accounts` table
    /// plus one live table — the pre-059 package shape of Step 2 flag F-3.
    /// </summary>
    private static void WriteLegacyPackage(string path)
    {
        var tables = new Dictionary<string, List<Dictionary<string, JsonElement>>>(StringComparer.OrdinalIgnoreCase)
        {
            ["accounts"] = [new Dictionary<string, JsonElement>
            {
                ["account_id"] = JsonSerializer.SerializeToElement(99),
                ["company_id"] = JsonSerializer.SerializeToElement(CompanyCode),
                ["account_code"] = JsonSerializer.SerializeToElement("9999")
            }],
            ["brands"] = [new Dictionary<string, JsonElement>
            {
                ["brand_id"] = JsonSerializer.SerializeToElement("BR-1"),
                ["company_id"] = JsonSerializer.SerializeToElement(CompanyGuid),
                ["brand_code"] = JsonSerializer.SerializeToElement("B1"),
                ["brand_name_ar"] = JsonSerializer.SerializeToElement("Brand One"),
                ["brand_name_en"] = JsonSerializer.SerializeToElement("Brand One")
            }]
        };
        var payload = SteiCrypto.Serialize(tables);
        var manifest = new SteiManifest
        {
            DataScope = "CompanyData",
            TableCount = tables.Count,
            RowCount = 2,
            PayloadHash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant(),
            SourceCompanyId = CompanyCode,
            SourceCompanyCode = CompanyCode
        };
        using var signingKey = SteiCrypto.LoadSigningKey();
        var publicKey = SteiCrypto.ExportPublicKey(signingKey);
        manifest.SigningKeyFingerprint = SteiCrypto.Fingerprint(publicKey);
        var encrypted = SteiCrypto.Encrypt(payload, "password123");
        manifest.Salt = Convert.ToBase64String(encrypted.Salt);
        manifest.Nonce = Convert.ToBase64String(encrypted.Nonce);
        manifest.Iterations = 310_000;
        // Signature data mirrors SteiSvc.BuildSignatureData exactly.
        var original = manifest.Signature;
        manifest.Signature = "";
        var manifestJson = SteiCrypto.Serialize(manifest);
        manifest.Signature = original;
        var signatureData = SHA256.HashData(manifestJson.Concat(SHA256.HashData(payload)).ToArray());
        manifest.Signature = Convert.ToBase64String(SteiCrypto.Sign(signingKey, signatureData));

        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        void Entry(string name, byte[] data)
        {
            var e = zip.CreateEntry(name, CompressionLevel.Optimal);
            using var s = e.Open();
            s.Write(data, 0, data.Length);
        }
        Entry("manifest.json", JsonSerializer.SerializeToUtf8Bytes(manifest, new JsonSerializerOptions { WriteIndented = true }));
        Entry("payload.bin", encrypted.Cipher);
        Entry("payload.tag", encrypted.Tag);
        Entry("signing-public.key", publicKey);
        Entry("format.txt", Encoding.UTF8.GetBytes("SHOUTECH-STEI\n"));
    }

    // ------------------------------------------------------------ fixture

    private static void SeedCompanyAndItem(TestDb db)
    {
        db.Exec($"INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code, language_code, is_active, is_deleted, created_at) VALUES ('{CompanyGuid}', '{CompanyCode}', 'Step10 Co', 'Step10 Co', 'SAR', 'en', 1, 0, '2026-01-01T00:00:00')");
        db.Exec($"INSERT INTO items (item_id, company_id, code, name, qty_on_hand, avg_cost, is_deleted) VALUES (1, '{CompanyCode}', 'MAT-1', 'Widget', 50, 10, 0)");
    }

    private static string WriteWorkbook(string root, string[] headers, object?[][] rows)
    {
        var path = Path.Combine(root, "import-" + Guid.NewGuid().ToString("N") + ".xlsx");
        var cols = headers.Select(h => new XlsxWrt.Col { Header = h, Width = 14 }).ToList();
        var data = rows.Select(r => (IReadOnlyList<object?>)r.ToList()).ToList();
        XlsxWrt.Write(path, "Sheet1", cols, data, rtl: false);
        return path;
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

    private static async Task<TestDb> MigratedDbAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "step10-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "test.db");
        Assert.True((await TstMig.ApplyAllAsync("SQLite", path)).Success);
        return new TestDb(root, path);
    }

    private sealed class TestDb(string root, string path) : IDisposable
    {
        public string Root { get; } = root;
        public string Path { get; } = path;

        private SqliteConnection Open()
        {
            var db = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path,
                Mode = SqliteOpenMode.ReadWrite,
                ForeignKeys = true
            }.ToString());
            db.Open();
            return db;
        }

        public void Exec(string sql)
        {
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        public string Scalar(string sql)
        {
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = sql;
            return cmd.ExecuteScalar()?.ToString() ?? "";
        }

        public long ScalarLong(string sql) => long.Parse(Scalar(sql));

        public bool TableExists(string table)
            => ScalarLong($"SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='{table}'") > 0;

        public HashSet<string> Columns(string table)
        {
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = $"PRAGMA table_info(\"{table}\")";
            using var reader = cmd.ExecuteReader();
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (reader.Read())
                set.Add(reader.GetString(1));
            return set;
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); }
            catch (IOException) { /* temp cleanup is best-effort */ }
        }
    }
}
