using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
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
///   * a pre-unification STEI package carrying a dropped legacy table
///     (accounts) imports WITHOUT recreating that table.
/// Execution requires Windows (net8.0-windows test host, DPAPI signing
/// key); the same scenarios are verified headlessly on any OS by the
/// Step 10 harness described in docs/FIX_PHASE_STEP1.md.
/// </summary>
public class DataExchangeStep10Tests
{
    private const string CompanyCode = "C1";
    private const string CompanyGuid = "11111111-1111-1111-1111-111111111111";

    [Fact]
    public void ReplaceImportKeyValidation_RejectsMissingPrimaryKeys()
    {
        var values = new Dictionary<string, object?> { ["name"] = "New row" };
        var error = Assert.Throws<InvalidDataException>(() =>
            DataExportSvc.ValidateReplaceImportKey(values, ["id"], Array.Empty<string>()));
        Assert.Contains("every primary-key value", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ReplaceImportKeyValidation_RejectsDuplicateCompositeKeys()
    {
        var values = new Dictionary<string, object?>
        {
            ["company_id"] = "C1",
            ["record_id"] = 42L
        };
        var existing = new[] { "C1\u001f42" };
        var error = Assert.Throws<InvalidDataException>(() =>
            DataExportSvc.ValidateReplaceImportKey(values, ["company_id", "record_id"], existing));
        Assert.Contains("duplicate primary keys", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ReplaceImportKeyValidation_AcceptsUniqueCompleteCompositeKey()
    {
        var values = new Dictionary<string, object?>
        {
            ["company_id"] = "C1",
            ["record_id"] = 42L
        };
        var key = DataExportSvc.ValidateReplaceImportKey(
            values, ["company_id", "record_id"], Array.Empty<string>());
        Assert.Equal("C1\u001f42", key);
    }

    [Fact]
    public void ReplaceImportKeyValidation_UsesCultureInvariantCompositeValues()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var values = new Dictionary<string, object?>
            {
                ["company_id"] = "C1",
                ["record_id"] = 12.5m
            };
            var key = DataExportSvc.ValidateReplaceImportKey(
                values, ["company_id", "record_id"], Array.Empty<string>());
            Assert.Equal("C1\u001f12.5", key);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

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
            Assert.Equal(41, seeds.Count);
            var datasetKeys = seeds.Select(seed => (string)seed.GetType().GetProperty("Key")!.GetValue(seed)!).ToHashSet(StringComparer.Ordinal);
            Assert.Contains("ItemsGroups", datasetKeys);
            Assert.Contains("ItemsGroupMaterials", datasetKeys);
            Assert.Contains("ItemsGroupPromotionRules", datasetKeys);
            Assert.Contains("MaterialPriceLists", datasetKeys);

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
    public async Task MaterialExport_IncludesEveryPopulatedUnitAndImportsTheOpenCollection()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndMaterial(db);
        AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
        AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co", 3);

        var units = Enumerable.Range(1, 15).Select(index => new
        {
            LineNo = index,
            UnitName = $"Flavor {index}",
            Factor = 1m,
            PriceSale = index * 0.375m,
            PricePurchase = (decimal?)null,
            PriceWholesale = (decimal?)null,
            PriceRetail = (decimal?)null,
            PriceSpecial = (decimal?)null,
            PriceExport = (decimal?)null,
            PriceDistributor = (decimal?)null,
            Barcode = $"8800000000{index:00000}"
        }).ToArray();
        var unitsJson = JsonSerializer.Serialize(units).Replace("'", "''", StringComparison.Ordinal);
        db.Exec($"UPDATE cls SET units_json = '{unitsJson}' WHERE material_id = 1");

        var option = new DataExportOption("Products", "Product cards and directory", "cls");
        var model = await DataExportSvc.BuildExportModelAsync(option, CompanyCode, "Step10 Co", "admin");
        var headers = model.Columns.Select(column => column.HeaderTextKey).ToArray();

        Assert.Contains("unit_15_name", headers);
        Assert.Contains("unit_15_barcode", headers);
        Assert.Contains("unit_15_sale_price", headers);
        Assert.Contains("name", headers);
        Assert.DoesNotContain("name_en", headers);
        Assert.Contains("avg_cost", headers);
        Assert.Contains("weight_net", headers);
        Assert.Contains("prices_json", headers);
        Assert.DoesNotContain("unit_15_purchase_price", headers);
        Assert.DoesNotContain("unit1", headers);
        Assert.DoesNotContain("unit2", headers);
        Assert.DoesNotContain("units_json", headers);

        var flavorColumn = Assert.Single(model.Columns, column => column.HeaderTextKey == "unit_15_name");
        Assert.Equal("Flavor 15", model.Rows.Single()[flavorColumn.Key]?.ToString());

        var path = Path.Combine(db.Root, "products-open-units.xlsx");
        await File.WriteAllBytesAsync(path, XptServ.RenderExcelBytes(model));
        AppHost.Permissions.GrantAllCatalogPermissions("u1");
        try
        {
            var result = await DataExportSvc.ImportExcelAsync(path, option, CompanyCode);
            Assert.Equal(1, result.UpsertedRows);

            using var restored = JsonDocument.Parse(db.Scalar("SELECT units_json FROM cls WHERE material_id = 1"));
            var restoredUnits = restored.RootElement.EnumerateArray().ToArray();
            Assert.Equal(15, restoredUnits.Length);
            Assert.Equal("Flavor 15", restoredUnits[14].GetProperty("UnitName").GetString());
            Assert.Equal("880000000000015", restoredUnits[14].GetProperty("Barcode").GetString());
            Assert.Equal(5.625m, restoredUnits[14].GetProperty("PriceSale").GetDecimal());
        }
        finally
        {
            AppHost.Permissions.Clear();
        }
    }

    [Fact]
    public async Task Migration166_SeparatesMaterialIdsFromClassIds()
    {
        using var db = await MigratedDbAsync();

        Assert.Equal(1L, db.ScalarLong("SELECT COUNT(*) FROM pragma_table_info('cls') WHERE name = 'material_id'"));
        Assert.Equal(0L, db.ScalarLong("SELECT COUNT(*) FROM pragma_table_info('cls') WHERE name = 'cls_id'"));
        Assert.Equal(1L, db.ScalarLong("SELECT COUNT(*) FROM pragma_table_info('itm_grp_cls') WHERE name = 'material_id'"));
        Assert.Equal(0L, db.ScalarLong("SELECT COUNT(*) FROM pragma_table_info('itm_grp_cls') WHERE name = 'cls_id'"));
        Assert.Equal(1L, db.ScalarLong("SELECT COUNT(*) FROM pragma_table_info('cls_cat') WHERE name = 'cls_id'"));
        Assert.Equal(1L, db.ScalarLong("SELECT COUNT(*) FROM pragma_table_info('cls_cat') WHERE name = 'parent_cls_id'"));
        Assert.Equal(0L, db.ScalarLong("SELECT COUNT(*) FROM pragma_table_info('cls_cat') WHERE name = 'cls_cat_id'"));
    }

    [Fact]
    public async Task ExcelImport_MaterialBulkSheet_CanAddNewMaterialsAndEditWholesalePricesAndUnits()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndMaterial(db);
        AppHost.Permissions.GrantAllCatalogPermissions("u1");
        AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
        AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co", 3);

        var workbook = WriteWorkbook(db.Root,
            ["Internal ID", "Item No", "Name", "price_wholesale",
             "unit_1_name", "unit_1_factor", "unit_1_sale_price", "unit_1_wholesale_price"],
            [[null, "MAT-BULK-NEW", "Bulk added material", "45.750",
              "Carton", "12", "5.250", "45.750"]]);
        var option = new DataExportOption("Products", "Product cards and directory", "cls");
        try
        {
            var preview = await DataExportSvc.PreviewExcelAsync(workbook, option);
            Assert.Contains("material_id", preview.MatchedColumns);
            Assert.Contains("code", preview.MatchedColumns);
            Assert.Contains("price_wholesale", preview.MatchedColumns);
            Assert.Contains("unit_1_name", preview.MatchedColumns);
            Assert.Equal(1, preview.NewRows);
            Assert.Equal(0, preview.UpdatedRows);
            Assert.Empty(preview.Issues);

            var result = await DataExportSvc.ImportExcelAsync(workbook, option, CompanyCode);
            Assert.Equal(1, result.UpsertedRows);
            Assert.Equal("Bulk added material", db.Scalar("SELECT name FROM cls WHERE code = 'MAT-BULK-NEW'"));
            Assert.Equal(45.750m, Convert.ToDecimal(db.Scalar("SELECT price_wholesale FROM cls WHERE code = 'MAT-BULK-NEW'"), CultureInfo.InvariantCulture));

            using var units = JsonDocument.Parse(db.Scalar("SELECT units_json FROM cls WHERE code = 'MAT-BULK-NEW'"));
            var unit = Assert.Single(units.RootElement.EnumerateArray());
            Assert.Equal("Carton", unit.GetProperty("UnitName").GetString());
            Assert.Equal(12m, unit.GetProperty("Factor").GetDecimal());
            Assert.Equal(5.250m, unit.GetProperty("PriceSale").GetDecimal());
            Assert.Equal(45.750m, unit.GetProperty("PriceWholesale").GetDecimal());
        }
        finally
        {
            AppHost.Permissions.Clear();
        }
    }

    [Fact]
    public async Task MaterialImportTemplate_IsBlankAndContainsEditablePricesAndFifteenUnitSlots()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndMaterial(db);
        AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
        AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co", 3);

        var model = await DataExportSvc.BuildMaterialImportTemplateAsync(
            CompanyCode, "Step10 Co", "admin");
        var headers = model.Columns.Select(column => column.HeaderTextKey).ToArray();

        Assert.Empty(model.Rows);
        Assert.Contains("material_id", headers);
        Assert.Contains("code", headers);
        Assert.Contains("name", headers);
        Assert.Contains("price_wholesale", headers);
        Assert.Contains("unit_15_name", headers);
        Assert.Contains("unit_15_factor", headers);
        Assert.Contains("unit_15_barcode", headers);
        Assert.DoesNotContain("qty_on_hand", headers);
        Assert.DoesNotContain("avg_cost", headers);
        Assert.DoesNotContain("cost", headers);
        Assert.DoesNotContain("units_json", headers);

        var path = Path.Combine(db.Root, "blank-material-template.xlsx");
        await File.WriteAllBytesAsync(path, XptServ.RenderExcelBytes(model));
        var preview = await DataExportSvc.PreviewExcelAsync(
            path, new DataExportOption("Products", "Product cards and directory", "cls"));
        Assert.Equal(0, preview.DataRows);
        Assert.Contains("material_id", preview.MatchedColumns);
        Assert.Contains("unit_15_name", preview.MatchedColumns);
    }

    [Fact]
    public async Task ProductClassExport_UsesOneLanguageNeutralNameColumn()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndMaterial(db);
        var columns = db.Columns("cls_cat");
        Assert.Contains("name", columns);
        Assert.DoesNotContain("category_name", columns);
        Assert.DoesNotContain("category_name_en", columns);

        db.Exec($"INSERT INTO cls_cat (cls_id, company_id, category_code, name, category_level, is_active, is_deleted, created_at) VALUES ('CAT-1', '{CompanyGuid}', 'CAT-01', 'Fasteners', 1, 1, 0, '2026-01-01T00:00:00')");
        AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
        AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co");

        var option = new DataExportOption("ProductClasses", "Product classes", "cls_cat");
        var localization = AppServiceHost.Localization;
        var previousLanguage = localization.GetCurrentLanguage();
        localization.SetLanguage("ar");
        try
        {
            var model = await DataExportSvc.BuildExportModelAsync(
                option, CompanyCode, "Step10 Co", "admin");

            var nameColumn = Assert.Single(model.Columns, column =>
                column.HeaderTextKey.Equals("name", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(model.Columns, column =>
                column.HeaderTextKey.Equals("category_name", StringComparison.OrdinalIgnoreCase) ||
                column.HeaderTextKey.Equals("category_name_en", StringComparison.OrdinalIgnoreCase));
            Assert.Equal("Fasteners", model.Rows.Single()[nameColumn.Key]?.ToString());
            Assert.Equal("Product classes", model.Title);
            Assert.Equal("Name", model.Translate("name"));
            Assert.Equal("Page", model.Translate("Report.Page"));
            Assert.False(model.Rtl);

            var serializeEncrypted = typeof(XptServ).GetMethod(
                "SerializeEncryptedPayload", BindingFlags.Static | BindingFlags.NonPublic)!;
            var encryptedPayload = (byte[])serializeEncrypted.Invoke(null, [model])!;
            using (var document = JsonDocument.Parse(encryptedPayload))
            {
                Assert.Equal("Product classes", document.RootElement.GetProperty("title").GetString());
                var nameHeader = document.RootElement.GetProperty("columns")
                    .EnumerateArray()
                    .Single(column => column.GetProperty("HeaderTextKey").GetString() == "name")
                    .GetProperty("header")
                    .GetString();
                Assert.Equal("Name", nameHeader);
            }

            var excelBytes = XptServ.RenderExcelBytes(model);
            using (var archive = new ZipArchive(new MemoryStream(excelBytes), ZipArchiveMode.Read))
            using (var sheet = new StreamReader(archive.GetEntry("xl/worksheets/sheet1.xml")!.Open()))
            {
                var worksheet = sheet.ReadToEnd();
                Assert.Contains("Name", worksheet);
                Assert.DoesNotContain(((char)0x0627).ToString(), worksheet);
            }

            var previousCulture = CultureInfo.CurrentCulture;
            var previousUiCulture = CultureInfo.CurrentUICulture;
            try
            {
                var arabicCulture = CultureInfo.GetCultureInfo("ar");
                CultureInfo.CurrentCulture = arabicCulture;
                CultureInfo.CurrentUICulture = arabicCulture;
                var cultureScope = typeof(XptServ).GetMethod(
                    "WithEnglishCulture", BindingFlags.Static | BindingFlags.NonPublic)!
                    .MakeGenericMethod(typeof(string));
                var renderedCulture = cultureScope.Invoke(null,
                    [new Func<string>(() => CultureInfo.CurrentCulture.Name)]);
                Assert.Equal("en-US", renderedCulture);
                Assert.Equal("ar", CultureInfo.CurrentCulture.Name);
                Assert.Equal("ar", CultureInfo.CurrentUICulture.Name);
            }
            finally
            {
                CultureInfo.CurrentCulture = previousCulture;
                CultureInfo.CurrentUICulture = previousUiCulture;
            }
        }
        finally
        {
            localization.SetLanguage(previousLanguage);
        }
    }

    [Fact]
    public async Task ExcelImport_ManualColumnMappings_ArePreviewedAndAppliedWithoutCompanyFieldAccess()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndMaterial(db);
        AppHost.Permissions.GrantAllCatalogPermissions("u1");
        AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
        AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co", 3);

        var workbook = WriteWorkbook(db.Root,
            ["Material Name", "SKU", "Internal ID"],
            [["Mapped material", "MAT-MAPPED-01", null]]);
        var option = new DataExportOption("Products", "Product cards and directory", "cls");
        try
        {
            var mappingOptions = await DataExportSvc.GetExcelColumnMappingsAsync(workbook, option);
            Assert.Equal(3, mappingOptions.Count);
            Assert.DoesNotContain("company_id", mappingOptions[0].AllowedFields, StringComparer.OrdinalIgnoreCase);

            var mappings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Material Name"] = "name",
                ["SKU"] = "code",
                ["Internal ID"] = "material_id"
            };
            var preview = await DataExportSvc.PreviewExcelAsync(
                workbook, option, columnMappings: mappings, replaceMode: false);
            Assert.Empty(preview.Issues);
            Assert.Equal(1, preview.NewRows);

            var imported = await DataExportSvc.ImportExcelAsync(
                workbook, option, CompanyCode, replaceMode: false, columnMappings: mappings);
            Assert.Equal(1, imported.UpsertedRows);
            Assert.Equal("Mapped material", db.Scalar("SELECT name FROM cls WHERE code = 'MAT-MAPPED-01'"));
        }
        finally
        {
            AppHost.Permissions.Clear();
        }
    }

    [Fact]
    public async Task ExcelImport_MaterialStaging_SkipsOnlyRowsFlaggedByCurrentPreflight()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndMaterial(db);
        AppHost.Permissions.GrantAllCatalogPermissions("u1");
        AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
        AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co", 3);

        var workbook = WriteWorkbook(db.Root,
            ["Material Name", "SKU", "Internal ID"],
            [["Staged material", "MAT-STAGED-01", null], [null, "MAT-INVALID-01", null]]);
        MoveWorksheetRow(workbook, 3, 5);
        var option = new DataExportOption("Products", "Product cards and directory", "cls");
        var mappings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Material Name"] = "name",
            ["SKU"] = "code",
            ["Internal ID"] = "material_id"
        };
        try
        {
            var preview = await DataExportSvc.PreviewExcelAsync(
                workbook, option, columnMappings: mappings, replaceMode: false);
            var issue = Assert.Single(preview.Issues);
            Assert.Equal(5, issue.RowNumber);

            await Assert.ThrowsAsync<InvalidDataException>(() => DataExportSvc.ImportExcelAsync(
                workbook, option, CompanyCode, replaceMode: false,
                columnMappings: mappings, skippedRows: new HashSet<int> { 2 }));
            Assert.Equal(0, db.ScalarLong("SELECT COUNT(*) FROM cls WHERE code IN ('MAT-STAGED-01', 'MAT-INVALID-01')"));

            var result = await DataExportSvc.ImportExcelAsync(
                workbook, option, CompanyCode, replaceMode: false,
                columnMappings: mappings, skippedRows: new HashSet<int> { 5 });

            Assert.Equal(1, result.UpsertedRows);
            Assert.Equal(1, result.SkippedRows);
            var auditDetails = db.Scalar("SELECT details FROM security_audit_log WHERE event_type = 'DATA_IMPORT' ORDER BY security_audit_id DESC LIMIT 1");
            Assert.Contains("skippedRows=1", auditDetails);
            Assert.Equal("Staged material", db.Scalar("SELECT name FROM cls WHERE code = 'MAT-STAGED-01'"));
            Assert.Equal(0, db.ScalarLong("SELECT COUNT(*) FROM cls WHERE code = 'MAT-INVALID-01'"));
        }
        finally
        {
            AppHost.Permissions.Clear();
        }
    }

    [Fact]
    public async Task ExcelImport_FailedWorkbookRollsBackOnlyItsOwnTransaction_AndNextWorkbookCanCommit()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndMaterial(db);
        AppHost.Permissions.GrantAllCatalogPermissions("u1");
        AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
        AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co", 3);

        var option = new DataExportOption("Products", "Product cards and directory", "cls");
        var mappings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Material Name"] = "name",
            ["SKU"] = "code",
            ["Internal ID"] = "material_id"
        };
        var failedWorkbook = WriteWorkbook(db.Root,
            ["Material Name", "SKU", "Internal ID"],
            [["Must roll back", "MAT-BATCH-ROLLBACK", null], [null, "MAT-BATCH-INVALID", null]]);
        var validWorkbook = WriteWorkbook(db.Root,
            ["Material Name", "SKU", "Internal ID"],
            [["Must commit", "MAT-BATCH-COMMIT", null]]);

        try
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => DataExportSvc.ImportExcelAsync(
                failedWorkbook, option, CompanyCode, replaceMode: false, columnMappings: mappings));

            Assert.Equal(0, db.ScalarLong(
                "SELECT COUNT(*) FROM cls WHERE code IN ('MAT-BATCH-ROLLBACK', 'MAT-BATCH-INVALID')"));

            var result = await DataExportSvc.ImportExcelAsync(
                validWorkbook, option, CompanyCode, replaceMode: false, columnMappings: mappings);

            Assert.Equal(1, result.UpsertedRows);
            Assert.Equal("Must commit", db.Scalar(
                "SELECT name FROM cls WHERE code = 'MAT-BATCH-COMMIT'"));
            Assert.Equal(0, db.ScalarLong(
                "SELECT COUNT(*) FROM cls WHERE code IN ('MAT-BATCH-ROLLBACK', 'MAT-BATCH-INVALID')"));
        }
        finally
        {
            AppHost.Permissions.Clear();
        }
    }

    // ------------------------------------------------------------ gating

    [Fact]
    public async Task Import_WithoutDataImportPermission_IsRefusedWithData4004_AndWritesNothing()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndMaterial(db);
        var xlsx = WriteWorkbook(db.Root,
            ["material_id", "company_id", "code", "name"],
            [[1L, CompanyCode, "MAT-1", "Renamed"]]);
        var option = new DataExportOption("Products", "Product cards and directory", "cls");
        try
        {
            AppHost.Permissions.Clear();
            AppState.CurrentUser = new UserInfo { Id = "u1", Username = "limited", CompanyId = CompanyCode };
            AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co");

            var ex = await Assert.ThrowsAsync<AppError>(() =>
                DataExportSvc.ImportExcelAsync(xlsx, option, CompanyCode));
            Assert.Equal(ErrorCodes.ImportPermissionDenied, ex.Code);
            Assert.Equal("Widget", db.Scalar("SELECT name FROM cls WHERE material_id = 1"));
            Assert.True(db.ScalarLong("SELECT COUNT(*) FROM security_audit_log WHERE event_type = 'DATA_IMPORT_DENIED'") >= 1);
        }
        finally { AppHost.Permissions.Clear(); }
    }

    [Fact]
    public async Task Import_WithPermission_WritesAuditRowWithCounts()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndMaterial(db);
        var xlsx = WriteWorkbook(db.Root,
            ["material_id", "company_id", "code", "name"],
            [[1L, CompanyCode, "MAT-1", "Renamed"]]);
        var option = new DataExportOption("Products", "Product cards and directory", "cls");
        try
        {
            AppHost.Permissions.GrantAllCatalogPermissions("u1");
            AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
            AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co");

            var result = await DataExportSvc.ImportExcelAsync(xlsx, option, CompanyCode);
            Assert.Equal(1, result.UpsertedRows);
            Assert.Equal("Renamed", db.Scalar("SELECT name FROM cls WHERE material_id = 1"));
            var details = db.Scalar("SELECT details FROM security_audit_log WHERE event_type = 'DATA_IMPORT' ORDER BY security_audit_id DESC LIMIT 1");
            Assert.Contains("dataset=Products", details);
            Assert.Contains("upserted=1", details);
        }
        finally { AppHost.Permissions.Clear(); }
    }

    [Fact]
    public async Task ExcelImport_UsesOneMaterialNameField()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndMaterial(db);
        var xlsx = WriteWorkbook(db.Root,
            ["material_id", "company_id", "code", "name"],
            [[1L, CompanyCode, "MAT-1", "Material in user language"]]);
        var option = new DataExportOption("Products", "Product cards and directory", "cls");
        try
        {
            AppHost.Permissions.GrantAllCatalogPermissions("u1");
            AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
            AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co");

            var result = await DataExportSvc.ImportExcelAsync(xlsx, option, CompanyCode);
            Assert.Equal(1, result.UpsertedRows);
            Assert.Equal("Material in user language", db.Scalar("SELECT name FROM cls WHERE material_id = 1"));

        }
        finally { AppHost.Permissions.Clear(); }
    }

    [Fact]
    public void MaterialExportAndImport_UseMaterialIdWhenTheSchemaProvidesIt()
    {
        var exportFields = typeof(DataExportSvc).GetMethod(
            "GetMaterialCardExportFieldNames", BindingFlags.Static | BindingFlags.NonPublic)!;
        var fields = ((IEnumerable<string>)exportFields.Invoke(
            null, ["cls", new[] { "material_id", "code", "name", "itm_grp_code" }])!).ToArray();

        Assert.Contains("material_id", fields);
        Assert.DoesNotContain("cls_id", fields);

        var matcher = typeof(DataExportSvc).GetMethod(
            "MatchImportColumn", BindingFlags.Static | BindingFlags.NonPublic)!;
        Assert.Equal("material_id", matcher.Invoke(
            null, ["Internal ID", new[] { "material_id", "code", "name" }, "cls"]));
    }

    [Fact]
    public void ExcelImport_ResolvesLocalizedHeadersFromTrustedWorkbookIdentity()
    {
        var resolver = typeof(DataExportSvc).GetMethod(
            "ResolveImportField", BindingFlags.Static | BindingFlags.NonPublic)!;
        var headers = new[] { "رقم الصنف", "اسم الصنف", "المجموعة" };
        var fields = new[] { "code", "name", "itm_grp_code" };

        Assert.Equal("code", resolver.Invoke(null, ["رقم الصنف", headers, fields, "cls"]));
        Assert.Equal("name", resolver.Invoke(null, ["اسم الصنف", headers, fields, "cls"]));
        Assert.Equal("itm_grp_code", resolver.Invoke(null, ["المجموعة", headers, fields, "cls"]));
        Assert.Equal("name", resolver.Invoke(null, ["Name", headers, fields, "cls"]));
    }

    [Fact]
    public async Task ExcelImport_MaterialCardExportLabels_ImportWithoutHiddenIdentityMarker()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndMaterial(db);
        db.Exec("INSERT INTO itm_grp (itm_grp_id, company_id, itm_grp_code, group_name, group_name_en, status, is_deleted) VALUES (10, 'C1', 'GRP-01', 'Group One', 'Group One', 'Active', 0)");
        var xlsx = WriteWorkbook(db.Root,
            [
                "Name", "Item No", "Internal ID", "Group Code", "Item Type",
                "Category", "Brand", "Model", "Color", "Size Spec",
                "Manufacturer", "Origin Country", "Source", "Alt Code", "Gtin",
                "Supplier Code", "Abc Class", "Status", "Is Stocked", "Is Purchased"
            ],
            [[
                "Updated Widget", "MAT-1", 1L, "GRP-01", "Stock",
                "CAT-01", "Brand A", "Model X", "Blue", "10x20",
                "Maker", "KW", "Local", "ALT-1", "1234567890123",
                "SUP-01", "A", "Active", true, true
            ]]);
        var option = new DataExportOption("Products", "Product cards and directory", "cls");
        try
        {
            AppHost.Permissions.GrantAllCatalogPermissions("u1");
            AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
            AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co");

            var preview = await DataExportSvc.PreviewExcelAsync(xlsx, option);
            Assert.Contains("material_id", preview.MatchedColumns);
            Assert.Contains("code", preview.MatchedColumns);

            var result = await DataExportSvc.ImportExcelAsync(xlsx, option, CompanyCode);
            Assert.Equal(1, result.UpsertedRows);
            Assert.Equal("Updated Widget", db.Scalar("SELECT name FROM cls WHERE material_id = 1"));
            Assert.Equal("GRP-01", db.Scalar("SELECT itm_grp_code FROM cls WHERE material_id = 1"));
            Assert.Equal("Stock", db.Scalar("SELECT item_type FROM cls WHERE material_id = 1"));
            Assert.Equal("CAT-01", db.Scalar("SELECT category FROM cls WHERE material_id = 1"));
            Assert.Equal("Brand A", db.Scalar("SELECT brand FROM cls WHERE material_id = 1"));
            Assert.Equal("Model X", db.Scalar("SELECT model FROM cls WHERE material_id = 1"));
            Assert.Equal("Blue", db.Scalar("SELECT color FROM cls WHERE material_id = 1"));
            Assert.Equal("10x20", db.Scalar("SELECT size_spec FROM cls WHERE material_id = 1"));
            Assert.Equal("Maker", db.Scalar("SELECT manufacturer FROM cls WHERE material_id = 1"));
            Assert.Equal("KW", db.Scalar("SELECT origin_country FROM cls WHERE material_id = 1"));
            Assert.Equal("Local", db.Scalar("SELECT source FROM cls WHERE material_id = 1"));
            Assert.Equal("ALT-1", db.Scalar("SELECT alt_code FROM cls WHERE material_id = 1"));
            Assert.Equal("1234567890123", db.Scalar("SELECT gtin FROM cls WHERE material_id = 1"));
            Assert.Equal("SUP-01", db.Scalar("SELECT supplier_code FROM cls WHERE material_id = 1"));
            Assert.Equal("A", db.Scalar("SELECT abc_class FROM cls WHERE material_id = 1"));
            Assert.Equal("Active", db.Scalar("SELECT status FROM cls WHERE material_id = 1"));
            Assert.Equal("1", db.Scalar("SELECT CAST(is_stocked AS TEXT) FROM cls WHERE material_id = 1"));
            Assert.Equal("1", db.Scalar("SELECT CAST(is_purchased AS TEXT) FROM cls WHERE material_id = 1"));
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
    public void ExcelImport_DecimalParser_RoundsAndStoresOnlyCompanyPrecision()
    {
        var parse = typeof(DataExportSvc).GetMethod(
            "ParseExcelValue",
            BindingFlags.Static | BindingFlags.NonPublic,
            binder: null,
            types: [typeof(string), typeof(string)],
            modifiers: null)!;
        var parseWithCompanyPrecision = typeof(DataExportSvc).GetMethod(
            "ParseExcelValue",
            BindingFlags.Static | BindingFlags.NonPublic,
            binder: null,
            types: [typeof(string), typeof(string), typeof(int)],
            modifiers: null)!;

        Assert.Equal(1.6m, parse.Invoke(null, ["1.6", "FractionalNumber"]));
        Assert.Equal(1.123457m, parse.Invoke(null, ["1.1234567", "FractionalNumber"]));
        Assert.Equal(4197.150m, parseWithCompanyPrecision.Invoke(
            null, ["4197.1499999999996", "FractionalNumber", 3]));
        Assert.Equal(5.333m, parseWithCompanyPrecision.Invoke(
            null, ["5.33333333", "Money", 3]));
        Assert.Equal(5.33m, parseWithCompanyPrecision.Invoke(
            null, ["5.33333333", "Money", 2]));

        var storedValue = (decimal)parseWithCompanyPrecision.Invoke(
            null, ["5.33333333", "Money", 3])!;
        Assert.Equal(7.333m, storedValue + 2.000m);
        Assert.Equal(4.222m, storedValue - 1.111m);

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
        SeedCompanyAndMaterial(db);
        db.Exec("UPDATE cls SET cost = 7, standard_cost = 8, last_purchase_cost = 9, landed_cost = 10, last_purchase_date = '2026-01-01' WHERE material_id = 1");
        var xlsx = WriteWorkbook(db.Root,
            ["material_id", "company_id", "code", "name", "qty_on_hand", "avg_cost", "cost", "standard_cost", "last_purchase_cost", "landed_cost", "last_purchase_date"],
            [[1L, CompanyCode, "MAT-1", "Renamed", 9999L, 999L, 70L, 80L, 90L, 100L, "2026-12-01"]]);
        var option = new DataExportOption("Products", "Product cards and directory", "cls");
        try
        {
            AppHost.Permissions.GrantAllCatalogPermissions("u1");
            AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
            AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co");

            var result = await DataExportSvc.ImportExcelAsync(xlsx, option, CompanyCode);
            Assert.Contains("qty_on_hand", result.RejectedBalanceColumns);
            Assert.Contains("avg_cost", result.RejectedBalanceColumns);
            Assert.Contains("cost", result.RejectedBalanceColumns);
            Assert.Contains("standard_cost", result.RejectedBalanceColumns);
            Assert.Contains("last_purchase_cost", result.RejectedBalanceColumns);
            Assert.Contains("landed_cost", result.RejectedBalanceColumns);
            Assert.Contains("last_purchase_date", result.RejectedBalanceColumns);
            Assert.Equal("Renamed", db.Scalar("SELECT name FROM cls WHERE material_id = 1"));
            Assert.Equal("50", db.Scalar("SELECT CAST(qty_on_hand AS TEXT) FROM cls WHERE material_id = 1"));
            Assert.Equal("10", db.Scalar("SELECT CAST(avg_cost AS TEXT) FROM cls WHERE material_id = 1"));
            Assert.Equal("7", db.Scalar("SELECT CAST(cost AS TEXT) FROM cls WHERE material_id = 1"));
            Assert.Equal("8", db.Scalar("SELECT CAST(standard_cost AS TEXT) FROM cls WHERE material_id = 1"));
            Assert.Equal("9", db.Scalar("SELECT CAST(last_purchase_cost AS TEXT) FROM cls WHERE material_id = 1"));
            Assert.Equal("10", db.Scalar("SELECT CAST(landed_cost AS TEXT) FROM cls WHERE material_id = 1"));
            Assert.Equal("2026-01-01", db.Scalar("SELECT last_purchase_date FROM cls WHERE material_id = 1"));
        }
        finally { AppHost.Permissions.Clear(); }
    }

    [Fact]
    public async Task ExcelImport_CannotOverwriteMaterialOwnedByAnotherCompany()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndMaterial(db);
        db.Exec("INSERT INTO companies (company_id, company_code, company_name, company_name_en, currency_code, language_code, decimal_places, is_active, is_deleted, created_at) VALUES ('22222222-2222-2222-2222-222222222222', 'C2', 'Other Co', 'Other Co', 'SAR', 'en', 3, 1, 0, '2026-01-01T00:00:00')");
        db.Exec("INSERT INTO cls (material_id, company_id, code, name, qty_on_hand, avg_cost, is_deleted) VALUES (2, 'C2', 'MAT-C2', 'Other company material', 12, 4, 0)");
        var xlsx = WriteWorkbook(db.Root,
            ["material_id", "company_id", "code", "name"],
            [[2L, "C2", "MAT-C2", "Attempted overwrite"]]);
        var option = new DataExportOption("Products", "Product cards and directory", "cls");
        try
        {
            AppHost.Permissions.GrantAllCatalogPermissions("u1");
            AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
            AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co");

            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                DataExportSvc.ImportExcelAsync(xlsx, option, CompanyCode));

            Assert.Contains("another company", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("Other company material", db.Scalar("SELECT name FROM cls WHERE material_id = 2"));
            Assert.Equal("C2", db.Scalar("SELECT company_id FROM cls WHERE material_id = 2"));
        }
        finally { AppHost.Permissions.Clear(); }
    }

    [Fact]
    public async Task ExcelImport_MaterialGroupCodeSynchronizesTheItemsGroupMembership()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndMaterial(db);
        db.Exec("INSERT INTO itm_grp (itm_grp_id, company_id, itm_grp_code, group_name, group_name_en, status, is_deleted) VALUES (10, 'C1', 'GRP-01', 'Group One', 'Group One', 'Active', 0)");
        var xlsx = WriteWorkbook(db.Root,
            ["material_id", "company_id", "code", "name", "Items Group"],
            [[1L, CompanyCode, "MAT-1", "Widget", "Group One"]]);
        var option = new DataExportOption("Products", "Product cards and directory", "cls");
        try
        {
            AppHost.Permissions.GrantAllCatalogPermissions("u1");
            AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
            AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co");

            var result = await DataExportSvc.ImportExcelAsync(xlsx, option, CompanyCode);

            Assert.Equal(1, result.UpsertedRows);
            Assert.Equal("GRP-01", db.Scalar("SELECT itm_grp_code FROM cls WHERE material_id = 1"));
            Assert.Equal(1, db.ScalarLong("SELECT COUNT(*) FROM itm_grp_cls WHERE company_id = 'C1' AND itm_grp_id = 10 AND material_id = 1"));
        }
        finally { AppHost.Permissions.Clear(); }
    }

    [Fact]
    public async Task ExcelImport_MaterialDatasetRejectsReplaceModeWithoutDeletingRows()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndMaterial(db);
        var xlsx = WriteWorkbook(db.Root,
            ["material_id", "company_id", "code", "name"],
            [[1L, CompanyCode, "MAT-1", "Widget"]]);
        var option = new DataExportOption("Products", "Product card and directory", "cls");
        try
        {
            AppHost.Permissions.GrantAllCatalogPermissions("u1");
            AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
            AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co");

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                DataExportSvc.ImportExcelAsync(xlsx, option, CompanyCode, replaceMode: true));

            Assert.Contains("safe upsert only", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(1, db.ScalarLong("SELECT COUNT(*) FROM cls WHERE company_id = 'C1' AND is_deleted = 0"));
            var failureAudit = db.Scalar("SELECT details FROM security_audit_log WHERE event_type = 'DATA_IMPORT_FAILED' ORDER BY security_audit_id DESC LIMIT 1");
            Assert.Contains("dataset=Products", failureAudit);
        }
        finally { AppHost.Permissions.Clear(); }
    }

    [Fact]
    public async Task ExcelImport_BalanceDataset_RefusedWithData4005()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndMaterial(db);
        var xlsx = WriteWorkbook(db.Root,
            ["stock_balance_id", "company_id", "material_id", "warehouse_id", "available_qty"],
            [[1L, CompanyCode, 1L, 1L, 5L]]);
        var option = new DataExportOption("OpeningStock", "Opening stock and balances", "cls_stock_balances",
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
        SeedCompanyAndMaterial(db);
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

    // ------------------------------------------------------------ legacy package

    [Fact]
    public async Task SteiImport_InvalidPackage_WritesFailureAudit()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndMaterial(db);
        AppHost.Permissions.GrantAllCatalogPermissions("u1");
        AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
        AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co", 3);
        var path = Path.Combine(db.Root, "invalid.stei");
        await File.WriteAllTextAsync(path, "not a valid encrypted package");
        try
        {
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                SteiSvc.ImportAsync(path, "password123", simulation: false));
            var failureAudit = db.Scalar("SELECT details FROM security_audit_log WHERE event_type = 'DATA_IMPORT_FAILED' ORDER BY security_audit_id DESC LIMIT 1");
            Assert.Contains("STEI full package", failureAudit);
            Assert.Contains("invalid.stei", failureAudit);
        }
        finally { AppHost.Permissions.Clear(); }
    }

    [Fact]
    public async Task EncryptedDatasetImport_InvalidContainer_WritesFailureAudit()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndMaterial(db);
        AppHost.Permissions.GrantAllCatalogPermissions("u1");
        AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
        AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co", 3);
        var path = Path.Combine(db.Root, "invalid.shx");
        await File.WriteAllTextAsync(path, "not a valid encrypted dataset");
        var option = new DataExportOption("Products", "Product card and directory", "cls");
        try
        {
            await Assert.ThrowsAnyAsync<Exception>(() =>
                DataExportSvc.ImportEncryptedAsync(path, option, CompanyCode));
            var failureAudit = db.Scalar("SELECT details FROM security_audit_log WHERE event_type = 'DATA_IMPORT_FAILED' ORDER BY security_audit_id DESC LIMIT 1");
            Assert.Contains("dataset=Products", failureAudit);
            Assert.Contains("invalid.shx", failureAudit);
        }
        finally { AppHost.Permissions.Clear(); }
    }

    [Fact]
    public async Task SteiRestore_ReplacesCompanyRowsAndRemapsCompanyGuidAcrossDatabases()
    {
        using var source = await MigratedDbAsync();
        using var target = await MigratedDbAsync();
        PointAppAt(source.Path);
        SeedCompanyAndMaterial(source);
        source.Exec("INSERT INTO brands (brand_id, company_id, brand_code, brand_name, brand_name_en) VALUES ('BR-SOURCE', '" + CompanyGuid + "', 'SRC', 'Source Brand', 'Source Brand')");
        var packagePath = Path.Combine(source.Root, "restore.stei");

        try
        {
            AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
            AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co", 3);
            var exported = await SteiSvc.ExportAsync(packagePath, "password123");
            Assert.True(exported.Success, exported.Message + " | " + string.Join(" ; ", exported.Errors));

            const string targetGuid = "22222222-2222-2222-2222-222222222222";
            PointAppAt(target.Path);
            target.Exec($"INSERT INTO companies (company_id, company_code, company_name, company_name_en, currency_code, language_code, decimal_places, is_active, is_deleted, created_at) VALUES ('{targetGuid}', '{CompanyCode}', 'Step10 Co', 'Step10 Co', 'SAR', 'en', 3, 1, 0, '2026-01-01T00:00:00')");
            target.Exec($"INSERT INTO cls (material_id, company_id, code, name, qty_on_hand, avg_cost, is_deleted) VALUES (1, '{CompanyCode}', 'MAT-OLD', 'Stale target material', 0, 0, 0)");
            target.Exec($"INSERT INTO brands (brand_id, company_id, brand_code, brand_name, brand_name_en) VALUES ('BR-TARGET', '{targetGuid}', 'OLD', 'Target Brand', 'Target Brand')");
            AppState.CurrentUser = new UserInfo { Id = "u1", Username = "admin", CompanyId = CompanyCode };
            AppState.SetCompany(CompanyCode, "Step10 Co", "Step10 Co", 3);

            var restored = await SteiSvc.ImportForRestoreAsync(packagePath, "password123");

            Assert.True(restored.Success, restored.Message + " | " + string.Join(" ; ", restored.Errors));
            Assert.Equal("Widget", target.Scalar("SELECT name FROM cls WHERE material_id = 1"));
            Assert.Equal(0, target.ScalarLong("SELECT COUNT(*) FROM brands WHERE brand_id = 'BR-TARGET'"));
            Assert.Equal(1, target.ScalarLong($"SELECT COUNT(*) FROM brands WHERE brand_id = 'BR-SOURCE' AND company_id = '{targetGuid}'"));
            Assert.Equal(0, target.ScalarLong($"SELECT COUNT(*) FROM brands WHERE company_id = '{CompanyGuid}'"));
        }
        finally
        {
            AppHost.Permissions.Clear();
        }
    }

    [Fact]
    public async Task SteiImport_LegacyTableInPackage_IsSkipped_NotRecreated()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        SeedCompanyAndMaterial(db);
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
                ["brand_name"] = JsonSerializer.SerializeToElement("Brand One"),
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

    private static void SeedCompanyAndMaterial(TestDb db)
    {
        db.Exec($"INSERT INTO companies (company_id, company_code, company_name, company_name_en, currency_code, language_code, decimal_places, is_active, is_deleted, created_at) VALUES ('{CompanyGuid}', '{CompanyCode}', 'Step10 Co', 'Step10 Co', 'SAR', 'en', 3, 1, 0, '2026-01-01T00:00:00')");
        db.Exec($"INSERT INTO cls (material_id, company_id, code, name, qty_on_hand, avg_cost, is_deleted) VALUES (1, '{CompanyCode}', 'MAT-1', 'Widget', 50, 10, 0)");
    }

    private static string WriteWorkbook(string root, string[] headers, object?[][] rows)
    {
        var path = Path.Combine(root, "import-" + Guid.NewGuid().ToString("N") + ".xlsx");
        var cols = headers.Select(h => new XlsxWrt.Col { Header = h, Width = 14 }).ToList();
        var data = rows.Select(r => (IReadOnlyList<object?>)r.ToList()).ToList();
        XlsxWrt.Write(path, "Sheet1", cols, data, rtl: false);
        return path;
    }

    private static void MoveWorksheetRow(string workbookPath, int sourceRow, int targetRow)
    {
        using var archive = ZipFile.Open(workbookPath, ZipArchiveMode.Update);
        var entry = archive.GetEntry("xl/worksheets/sheet1.xml")
            ?? throw new InvalidDataException("The test workbook worksheet is missing.");
        XDocument document;
        using (var source = entry.Open())
            document = XDocument.Load(source);

        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var row = document.Root?.Element(ns + "sheetData")?.Elements(ns + "row")
            .Single(element => (string?)element.Attribute("r") == sourceRow.ToString(CultureInfo.InvariantCulture))
            ?? throw new InvalidDataException("The test workbook row is missing.");
        row.SetAttributeValue("r", targetRow.ToString(CultureInfo.InvariantCulture));
        foreach (var cell in row.Elements(ns + "c"))
        {
            var reference = (string?)cell.Attribute("r")
                ?? throw new InvalidDataException("The test workbook cell reference is missing.");
            var column = new string(reference.TakeWhile(char.IsLetter).ToArray());
            cell.SetAttributeValue("r", column + targetRow.ToString(CultureInfo.InvariantCulture));
        }

        entry.Delete();
        var replacement = archive.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.Optimal);
        using var destination = replacement.Open();
        document.Save(destination);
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
        Assert.True((await SchemaMigrator.ApplyAllAsync("SQLite", path)).Success);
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
