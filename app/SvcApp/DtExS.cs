using System.Data.Common;
using System.IO.Compression;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using System.Reflection;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.App;
using ShouTech.App.Configuration;
using ShouTech.App.Reporting;
using ShouTech.App.Views;

using ShouTech.Domain;
namespace ShouTech.App.Services;

/// <summary>A user-facing export item backed by a known business table.</summary>
public sealed record DataExportOption(
    string Key,
    string DisplayName,
    string TableName,
    DataExportFilter Filter = DataExportFilter.None,
    bool IsSystemInfo = false,
    DatasetImportPolicy Policy = DatasetImportPolicy.Master)
{
    /// <summary>Never surface the internal record dump (Key / Policy /
    /// flags) in a field: any combo/list surface that does not honour
    /// DisplayMemberPath (selection-box text, editable text, automation)
    /// shows the display name only. Owner live defect 2026-12-17:
    /// DatWin dataset combo showed the raw record ToString.</summary>
    public override string ToString() => DisplayName;
}

/// <summary>
/// How a dataset may be imported (Step 10). Export is always allowed
/// (subject to DATA.EXPORT at the window); import is classified because
/// a spreadsheet upsert bypasses every posting engine:
/// <list type="bullet">
/// <item><see cref="Master"/> — master data: Excel upsert allowed, but
/// live balance columns are stripped and reported, never written.</item>
/// <item><see cref="PackageOnly"/> — transactional data (documents,
/// journal entries, movements, cheques, production orders): Excel
/// import refused with DATA-4006 and single-table .stei dataset
/// import/export refused with DATA-4007. One table alone cannot carry
/// a document with its lines, journal and stock effects, so landing
/// it directly would bypass every posting engine; these datasets are
/// exportable for reporting (Excel/PDF) and travel for import only
/// inside a full company .stei package, or are posted in the app.</item>
/// <item><see cref="EngineOwned"/> — balance/layer state owned by the
/// stock valuation engine: Excel import refused with DATA-4005 and
/// single-table .stei dataset import/export refused with DATA-4007;
/// balances change only through posted movements, or arrive with
/// their movements in a full company package / restore.</item>
/// </list>
/// </summary>
public enum DatasetImportPolicy
{
    Master,
    PackageOnly,
    EngineOwned
}

public enum DataExportFilter
{
    None,
    Sales,
    Returns,
    OpeningStock,
    CustomerParties,
    SupplierParties,
    CustomerGroups,
    SupplierGroups,
    SalesDocuments,
    SalesReturnDocuments,
    PurchaseDocuments,
    PurchaseReturnDocuments,
    SalesLines,
    SalesReturnLines,
    PurchaseLines,
    PurchaseReturnLines,
    JournalEntryLines,
    ProductionOrderLines
}

/// <summary>
/// Result of an Excel dataset import.
/// Upsert mode only writes rows present in the file.
/// Replace mode also removes (soft-delete when available) company rows absent from the file.
/// </summary>
public sealed record ExcelImportResult(
    int UpsertedRows,
    int DeletedRows,
    bool ReplaceMode,
    string DatasetKey,
    string TableName)
{
    public int DataRows { get; init; }
    public IReadOnlyList<string> MatchedColumns { get; init; } = [];
    public IReadOnlyList<string> SkippedColumns { get; init; } = [];
    public bool FollowedWorkbookIdentity { get; init; }
    /// <summary>
    /// Balance columns present in the workbook but deliberately NOT
    /// written (Step 10): live balances change only through posting.
    /// </summary>
    public IReadOnlyList<string> RejectedBalanceColumns { get; init; } = [];
}

/// <summary>Read-only look at an .xlsx before any database write.</summary>
public sealed record ExcelImportPreview(
    bool HasIdentityMarker,
    string DatasetKey,
    string TableName,
    int DataRows,
    IReadOnlyList<string> MatchedColumns,
    IReadOnlyList<string> SkippedColumns,
    bool DatasetDiffersFromSelection)
{
    /// <summary>Added columns that have a place in the database
    /// and will be imported into their fields (owner 2026-12-18).</summary>
    public IReadOnlyList<string> ExtraColumns { get; init; } = [];
    /// <summary>Required columns missing from the file.</summary>
    public IReadOnlyList<string> MissingRequired { get; init; } = [];
    /// <summary>Pre-import validation errors (duplicates, type /
    /// decimal errors). Nothing is inserted while any exist.</summary>
    public IReadOnlyList<string> ValidationErrors { get; init; } = [];
    public bool IsValid => ValidationErrors.Count == 0 && MissingRequired.Count == 0;
    /// <summary>Attached-file table for the DatWin preview grid
    /// (owner 2026-12-23): the file's own columns and first rows,
    /// shown non-editable beside the check result.</summary>
    public IReadOnlyList<string> PreviewHeaders { get; init; } = [];
    public IReadOnlyList<IReadOnlyList<string?>> PreviewRows { get; init; } = [];
}


/// <summary>
/// Exports curated business datasets to the report service's Excel and PDF
/// writers. Table names are selected only from the static catalog below.
/// </summary>
public static class DataExportSvc
{
    private const string LogClass = "DataExchange";

    private static void LogInfo(string message)
    {
        try { AppServiceHost.Logging.LogInfo(LogClass, message); } catch (Exception exL72) {
            AppHost.Errors.Report(ErrorCodes.ExportFailed, exL72, "DataExportSvc.LogInfo"); }
    }

    private static void LogWarn(string message)
    {
        try { AppServiceHost.Logging.LogWarning(LogClass, message); } catch (Exception exL77) {
            AppHost.Errors.Report(ErrorCodes.ExportFailed, exL77, "DataExportSvc.LogWarn"); }
    }

    private static void LogError(string message, Exception? ex = null)
    {
        try
        {
            if (ex != null) AppServiceHost.Logging.LogError(LogClass, message, ex);
            else AppServiceHost.Logging.LogError(LogClass, message);
        }
        catch (Exception exL87)
        {
            AppHost.Errors.Report(ErrorCodes.ExportFailed, exL87, "DataExportSvc.LogError");
        }
    }

    private static void LogOp(string action, string message)
    {
        try { AppServiceHost.Logging.LogOperation(LogClass, action, message); } catch (Exception exL92) {
            AppHost.Errors.Report(ErrorCodes.ExportFailed, exL92, "DataExportSvc.LogOp"); }
    }

    private sealed record DatasetIdentity(
        int Version,
        string Key,
        string TableName,
        string[] Headers,
        string[] Fields,
        string[] Types);

    private sealed record ExcelSheet(IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<string?>> Rows);

    private sealed record DatasetSeed(
        string Key,
        string EnglishName,
        string[] TableCandidates,
        DataExportFilter Filter = DataExportFilter.None,
        DatasetImportPolicy Policy = DatasetImportPolicy.Master);

    // Step 10 catalog repair (sweep DX-02): every seed below resolves to
    // a table that EXISTS in the current schema (post Steps 2/4/8) and
    // carries a company scope — its own company_id column, a parent
    // document join for line tables, or the companies row itself.
    // Removed seeds (table does not exist; see docs/FIX_PHASE_STEP1.md
    // for the per-seed reconciliation): Branches, AccountTypes,
    // ProductClassAttributes, ProductUnits, CustomerContacts,
    // CustomerAddresses, SupplierContacts, Employees, Departments,
    // JobTitles, WarehouseLocations, WarehouseZones, WarehouseTypes,
    // TaxCodes, StockAdjustments, StockAdjustmentLines,
    // StockReservations, Batches, SerialNumbers, ValuationMethods,
    // ProductValuation, ValuationHistory, WorkCenters, ReceiptVouchers,
    // PaymentVouchers, PosSessions — and BankAccounts (Step 8).
    // Customers/Suppliers (and their groups) now read the ONE canonical
    // party master (parties / party_groups, Step 4) split by kind;
    // documents read the real document tables (sales_documents /
    // purchase_documents) split by doc_kind; production orders read the
    // repository-canonical mfg_orders family.
    private static readonly DatasetSeed[] Catalog =
    [
        new("Company", "Company data", ["companies"], Policy: DatasetImportPolicy.PackageOnly),
        new("Accounts", "Chart of accounts", ["chart_of_accounts"]),
        new("Items", "Item cards and directory", ["items"]),
        new("ItemClasses", "Item classes", ["item_classes"]),
        new("Brands", "Brands", ["brands"]),
        new("ItemAttributes", "Item attributes", ["item_attributes"]),
        new("ItemSuppliers", "Item suppliers", ["item_suppliers"]),
        new("ItemBarcodes", "Item barcodes", ["item_extra_barcodes"]),
        new("Customers", "Customer cards", ["parties"], DataExportFilter.CustomerParties),
        new("CustomerGroups", "Customer groups", ["party_groups"], DataExportFilter.CustomerGroups),
        new("Suppliers", "Supplier cards", ["parties"], DataExportFilter.SupplierParties),
        new("SupplierGroups", "Supplier groups", ["party_groups"], DataExportFilter.SupplierGroups),
        new("SalesRepresentatives", "Sales representatives", ["sales_reps"]),
        new("SalesRepresentativeTargets", "Sales representative targets", ["sales_rep_targets"]),
        new("Warehouses", "Warehouses", ["warehouses"]),
        new("Units", "Units of measure", ["units_of_measure"]),
        new("FiscalYears", "Fiscal years", ["fiscal_years"]),
        new("Currencies", "Currencies and rates", ["currencies"]),
        new("CurrencyRates", "Currency exchange rates", ["currency_rates"]),
        new("Banks", "Banks and bank accounts", ["banks"]),
        new("Sales", "Sales invoices", ["sales_documents"], DataExportFilter.SalesDocuments, DatasetImportPolicy.PackageOnly),
        new("SalesLines", "Sales invoice details", ["sales_document_lines"], DataExportFilter.SalesLines, DatasetImportPolicy.PackageOnly),
        new("SalesReturns", "Sales returns", ["sales_documents"], DataExportFilter.SalesReturnDocuments, DatasetImportPolicy.PackageOnly),
        new("SalesReturnLines", "Sales return details", ["sales_document_lines"], DataExportFilter.SalesReturnLines, DatasetImportPolicy.PackageOnly),
        new("Purchases", "Purchase invoices", ["purchase_documents"], DataExportFilter.PurchaseDocuments, DatasetImportPolicy.PackageOnly),
        new("PurchaseLines", "Purchase invoice details", ["purchase_document_lines"], DataExportFilter.PurchaseLines, DatasetImportPolicy.PackageOnly),
        new("PurchaseReturns", "Purchase returns", ["purchase_documents"], DataExportFilter.PurchaseReturnDocuments, DatasetImportPolicy.PackageOnly),
        new("PurchaseReturnLines", "Purchase return details", ["purchase_document_lines"], DataExportFilter.PurchaseReturnLines, DatasetImportPolicy.PackageOnly),
        new("OpeningStock", "Opening stock and balances", ["item_stock_balances"], Policy: DatasetImportPolicy.EngineOwned),
        new("StockMovements", "Inventory movements", ["item_stock_movements"], Policy: DatasetImportPolicy.PackageOnly),
        new("CostLayers", "Inventory cost layers", ["stock_cost_layers"], Policy: DatasetImportPolicy.EngineOwned),
        new("ProductionOrders", "Production orders", ["mfg_orders"], Policy: DatasetImportPolicy.PackageOnly),
        new("ProductionOrderLines", "Production order details", ["mfg_order_lines"], DataExportFilter.ProductionOrderLines, DatasetImportPolicy.PackageOnly),
        new("PosTerminals", "POS terminals", ["pos_terminals"]),
        new("JournalEntries", "Journal entries", ["journal_entries"], Policy: DatasetImportPolicy.PackageOnly),
        new("JournalEntryLines", "Journal entry details", ["journal_entry_lines"], DataExportFilter.JournalEntryLines, DatasetImportPolicy.PackageOnly),
        new("Cheques", "Cheques", ["cheques"], Policy: DatasetImportPolicy.PackageOnly),
        // Source-linked installments (migration 217): plans, schedule
        // and collections travel together in the full company package
        // only — single-table import could orphan a plan from its
        // source invoice or a collection from its voucher.
        new("InstallmentPlans", "Installment plans", ["installments"], Policy: DatasetImportPolicy.PackageOnly),
        new("InstallmentSchedule", "Installment schedule", ["installment_schedule"], Policy: DatasetImportPolicy.PackageOnly),
        new("InstallmentCollections", "Installment collections", ["installment_collections"], Policy: DatasetImportPolicy.PackageOnly)
    ];

    /// <summary>
    /// The catalog seed for an option, or null when the option is not a
    /// catalog dataset. Import policy is ALWAYS read from this seed,
    /// never from <see cref="DataExportOption.Policy"/>: that property
    /// is caller-supplied (it defaults to Master), so trusting it would
    /// let a caller re-label a transactional dataset as master data and
    /// walk it past every posting-ownership refusal.
    /// </summary>
    private static DatasetSeed? FindSeed(DataExportOption option)
        => Catalog.FirstOrDefault(x => x.Key == NormalizeLegacyDatasetKey(option.Key)
            && x.Filter == option.Filter &&
            x.TableCandidates.Contains(option.TableName, StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// Live balance columns per table (Step 10): values the posting /
    /// valuation engines own. A single-table import of a Master dataset
    /// has these columns stripped and reported — the file may carry
    /// them (exports do), but importing never writes them, so a stale
    /// file cannot overwrite a live balance (sweep DX-04).
    /// </summary>
    // One definition for every single-table import path (Excel, .shx,
    // .stei dataset): DataExchangeGuard.EngineOwnedColumnsByTable.
    private static IReadOnlyDictionary<string, string[]> BalanceColumnsByTable
        => DataExchangeGuard.EngineOwnedColumnsByTable;

    /// <summary>
    /// Tables whose company_id stores the company's internal Guid
    /// (companies.company_id) — exactly the catalog tables whose schema
    /// declares FOREIGN KEY (company_id) REFERENCES companies. Every
    /// other catalog table stores the company CODE. Export scoping
    /// matches BOTH keys, so it is correct for either family; import
    /// forcing must pick the family's own shape (Step 9 dual-key rule).
    /// </summary>
    private static readonly HashSet<string> GuidCompanyTables =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "chart_of_accounts", "fiscal_years", "brands", "item_classes", "units_of_measure"
        };

    /// <summary>Parent scope for line tables that carry no company_id of their own.</summary>
    private sealed record ParentScope(string ParentTable, string ParentKey, string ChildKey);

    private static readonly Dictionary<string, ParentScope> ParentScopeByTable =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["sales_document_lines"] = new("sales_documents", "doc_id", "doc_id"),
            ["purchase_document_lines"] = new("purchase_documents", "doc_id", "doc_id"),
            ["journal_entry_lines"] = new("journal_entries", "journal_entry_id", "journal_entry_id"),
            ["mfg_order_lines"] = new("mfg_orders", "id", "order_id")
        };

    private static readonly string[] ItemCardExportFields =
    [
        "item_id", "code", "name", "group_code", "item_type", "class_code",
        "brand", "model", "color", "size_spec", "manufacturer", "origin_country", "source",
        "alt_code", "gtin", "supplier_code", "abc_class", "status", "is_stocked", "is_purchased",
        "is_sold", "is_produced", "is_service", "notes",
        // Price types only (Man 2026-12-24).
        "default_unit", "purchase_unit", "sales_unit", "cost_method", "cost",
        "price_wholesale", "price_special", "price_list",
        "price_cost", "price_currency", "allow_invoice_disc",
        "price_includes_tax", "qty_on_hand", "min_qty", "max_qty", "reorder_qty", "safety_stock",
        "default_warehouse", "shelf_bin", "lead_time_days", "has_expiry", "shelf_life_days",
        "has_serial", "has_batch", "is_taxable", "tax_rate", "tax_code", "acc_inventory",
        "acc_sales", "acc_sales_return", "acc_cogs", "acc_purchase", "acc_purchase_return",
        "acc_expense", "acc_wip", "allow_sale", "allow_purchase", "allow_return",
        "allow_negative", "image_path", "image_data", "image_mime", "description"
    ];

    public static async Task<IReadOnlyList<DataExportOption>> GetAvailableOptionsAsync(CancellationToken ct = default)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(ct);
        var tables = await GetTableNamesAsync(connection, ct);
        var options = new List<DataExportOption>();

        foreach (var seed in Catalog)
        {
            var table = ResolveTableName(tables, seed.TableCandidates);
            if (table == null)
                continue;

            var display = AppServiceHost.Localization.GetString(
                $"DataExchange.Datasets.{seed.Key}", seed.EnglishName);
            options.Add(new DataExportOption(seed.Key, display, table, seed.Filter, Policy: seed.Policy));
        }

        options.Insert(0, new DataExportOption(
            "SystemInfo",
            AppServiceHost.Localization.GetString("DataExchange.Datasets.SystemInfo", "Company, database and backup information"),
            string.Empty,
            IsSystemInfo: true));
        return options;
    }

    internal static string? ResolveTableName(
        IEnumerable<string> tableNames,
        IEnumerable<string> tableCandidates)
    {
        ArgumentNullException.ThrowIfNull(tableNames);
        ArgumentNullException.ThrowIfNull(tableCandidates);
        var available = tableNames.ToArray();
        foreach (var candidate in tableCandidates)
        {
            var actualName = available.FirstOrDefault(name =>
                string.Equals(name, candidate, StringComparison.Ordinal));
            actualName ??= available.FirstOrDefault(name =>
                string.Equals(name, candidate, StringComparison.OrdinalIgnoreCase));
            if (actualName != null)
                return actualName;
        }
        return null;
    }

    public static async Task<XptServ.ExportModel> BuildExportModelAsync(
        DataExportOption option,
        string companyCode,
        string companyName,
        string generatedBy,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(option);
        if (option.IsSystemInfo)
            return BuildSystemInfoModel(option, companyCode, companyName, generatedBy);

        if (FindSeed(option) == null)
            throw new InvalidOperationException("The selected dataset is not in the export catalog.");

        await using var connection = CreateConnection();
        await connection.OpenAsync(ct);
        // Phase 4: defense in depth — beyond the static catalog check above, the
        // table must exist in the live schema before its name is interpolated.
        await SqlIdentifier.RequireTableAsync(connection, option.TableName, ct);
        // Step 10 (DX-01): EVERY dataset export is scoped to the active
        // company. The scope matches the company's OWN keys (its code and
        // its internal Guid — the schema's dual-key reality, Steps 4/9),
        // never another company's, and fails closed when the company
        // cannot be resolved: an unscoped SELECT * is not a fallback.
        var tableColumns = await GetColumnNamesAsync(connection, option.TableName, ct);
        // Product-class exports must never leak the retired Arabic/English split.
        // Migration 129 renames the canonical value to name and removes both legacy
        // columns; fail closed if an older tenant database has not applied it.
        if (option.TableName.Equals("item_classes", StringComparison.OrdinalIgnoreCase))
        {
            if (!tableColumns.Contains("name", StringComparer.OrdinalIgnoreCase) ||
                tableColumns.Contains("class_name_ar", StringComparer.OrdinalIgnoreCase) ||
                tableColumns.Contains("class_name_en", StringComparer.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "Product-class export requires the language-neutral class-name migration (129). Apply pending database migrations, then export again.");
            }
        }
        // Use declared database column types for the workbook identity. Runtime
        // values are not a schema: SQLite may return Int64 for a NUMERIC/REAL
        // column when a particular row happens to contain an integral value.
        // Deriving the import type from that runtime value mislabels decimal
        // fields as WholeNumber and makes a valid value such as 1.6 fail on
        // re-import.
        var declaredColumnTypes = await GetColumnTypeMapAsync(connection, option.TableName, ct);
        var columnDefaults = await GetColumnDefaultMapAsync(connection, option.TableName, ct);
        var (sql, scopeParameters) = await BuildScopedExportQueryAsync(connection, option, tableColumns, companyCode, ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in scopeParameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }
        // Canonical class cards (item_groups kind='class', the store
        // ClsWin / MatCard / the items directory read) load BEFORE the
        // reader opens on this connection.
        var classCards = IsItemsTable(option.TableName)
            ? await LoadClassCardsAsync(connection, companyCode, ct)
            : new List<ClassCard>();
        await using var reader = await command.ExecuteReaderAsync(ct);

        var fields = Enumerable.Range(0, reader.FieldCount)
            .Where(i => reader.GetFieldType(i) != typeof(byte[]) ||
                    reader.GetName(i).Equals("image_data", StringComparison.OrdinalIgnoreCase))
            .Select(i => new { Index = i, Name = reader.GetName(i), Type = reader.GetFieldType(i) })
            .ToList();
        var fieldsByName = fields.ToDictionary(field => field.Name, StringComparer.OrdinalIgnoreCase);
        if (IsItemsTable(option.TableName) && !fieldsByName.ContainsKey("name"))
            throw new InvalidOperationException(
                "Item cards cannot be exported because the active items table is missing its required language-neutral name column. Recreate or migrate the company database before exporting.");
        fields = GetItemCardExportFieldNames(option.TableName, fieldsByName.Keys)
            .Select(name => fieldsByName[name])
            .ToList();
        if (fields.Count == 0)
            throw new InvalidOperationException("This dataset does not contain exportable columns.");

        var columnKeys = fields.Select((f, i) => $"Column{i + 1}").ToArray();
        var columns = fields.Select((field, i) => new RptCol
        {
            Key = columnKeys[i],
            HeaderTextKey = field.Name,
            Type = field.Name.Equals("image_data", StringComparison.OrdinalIgnoreCase)
                ? RptColType.Text
                : declaredColumnTypes.TryGetValue(field.Name, out var declaredType) &&
                Enum.TryParse<RptColType>(declaredType, out var schemaType)
                    ? schemaType
                    : GetColumnType(field.Name, field.Type),
            Width = 140
        }).ToArray();
        var rows = new List<IReadOnlyDictionary<string, object?>>();

        var classColumnKey = IsItemsTable(option.TableName)
            ? Enumerable.Range(0, fields.Count)
                .Where(i => fields[i].Name.Equals("class_code", StringComparison.OrdinalIgnoreCase))
                .Select(i => columnKeys[i]).FirstOrDefault()
            : null;

        while (await reader.ReadAsync(ct))
        {
            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (var i = 0; i < fields.Count; i++)
            {
                var value = reader.GetValue(fields[i].Index);
                row[columnKeys[i]] = value is DBNull ? null
                    : value is byte[] blob ? Convert.ToBase64String(blob) : value;
            }
            // Item cards: show the class NAME, not the stored card code.
            if (classColumnKey != null && row[classColumnKey] is not null)
                row[classColumnKey] = ClassCodeToName(
                    Convert.ToString(row[classColumnKey], CultureInfo.InvariantCulture),
                    classCards);
            rows.Add(row);
        }

        if (rows.Count == 0)
            throw new InvalidOperationException("No records were found for the selected dataset and company.");

        if (IsItemsTable(option.TableName))
            (columns, rows) = ExpandItemUnitColumns(columns, rows);

        // Owner 2026-12-18: do not export columns empty for every
        // row, nor columns that are entirely zero/default where
        // omitting them is safe (the column default is zero/empty,
        // so import restores the same value); identity/key columns
        // always stay for round-trip. Import maps by header name,
        // so any subset/order of headers is accepted.
        bool IsDefaultValue(RptCol c, object? v)
        {
            if (v is null || v is string { Length: 0 } ||
                v is string text && string.IsNullOrWhiteSpace(text))
                return true;
            var isZero = v switch
            {
                bool b => !b,
                decimal d => d == 0m,
                double d => d == 0d,
                float f => f == 0f,
                long l => l == 0,
                int i => i == 0,
                short sh => sh == 0,
                byte by => by == 0,
                _ => false
            };
            if (!isZero)
                return false;
            // Zero is omittable only when the schema default is
            // zero/empty (or the field is a dynamic unit field,
            // whose absence means "not set"). A zero in a column
            // defaulting to 1 (e.g. is_stocked) must travel.
            if (IsDynamicUnitField(c.HeaderTextKey) ||
                c.HeaderTextKey.StartsWith("price_", StringComparison.OrdinalIgnoreCase))
                return true; // all-zero price columns never exported
            return columnDefaults.TryGetValue(c.HeaderTextKey, out var dflt) &&
                   (dflt is null || dflt.Trim() is "0" or "0.0" or "false" or "FALSE" or "''");
        }
        var keep = columns.Where(c =>
            c.HeaderTextKey.EndsWith("_id", StringComparison.OrdinalIgnoreCase)
            || c.HeaderTextKey.Equals("code", StringComparison.OrdinalIgnoreCase)
            || c.HeaderTextKey.Equals("name", StringComparison.OrdinalIgnoreCase)
            || rows.Any(r => !IsDefaultValue(c,
                r.TryGetValue(c.Key, out var v) ? v : null))).ToArray();
        if (keep.Length > 0 && keep.Length < columns.Length)
        {
            columns = keep;
            rows = rows.Select(r => (IReadOnlyDictionary<string, object?>)keep
                .ToDictionary(c => c.Key, c => r.TryGetValue(c.Key, out var v) ? v : null,
                    StringComparer.Ordinal)).ToList();
        }

        // Owner 2026-12-17: exported/imported files exclusively
        // English headers regardless of UI language; data values
        // remain as entered.
        var translatedHeaders = columns.ToDictionary(
            c => c.HeaderTextKey,
            c => IsItemsTable(option.TableName) ? ExportHeaderLabel(c.HeaderTextKey) : Humanize(c.HeaderTextKey),
            StringComparer.Ordinal);

        return new XptServ.ExportModel
        {
            ReportKey = $"DataExport.{option.Key}",
            Title = option.DisplayName,
            FileName = $"ShouTech_{option.Key}",
            CompanyName = companyName,
            GeneratedBy = generatedBy,
            FilterSummary =
                $"{rows.Count.ToString("N0", CultureInfo.CurrentCulture)} records | User: {generatedBy} | Company: {companyCode} | At: {AppClock.LocalNow:yyyy-MM-dd HH:mm:ss}",
            Columns = columns,
            Rows = rows,
            Rtl = false,
            Translate = key => translatedHeaders.TryGetValue(key, out var label) ? label : key,
            // These labels ARE the English Title-Case export headers
            // (Cls Id, Item No, Class, Unit1 Factor, ...); XptServ
            // must use them verbatim instead of re-resolving the raw
            // snake_case field name through localization, which
            // produced the mixed snake_case/Title Case sheet.
            TranslateIsEnglish = true,
            DatasetIdentityHeader = CreateDatasetIdentityHeader(option, columns, translatedHeaders)
        };
    }

    /// <summary>Dynamic unlimited-unit export fields:
    /// unit{n}, unit{n}_factor, unit{n}_barcode,
    /// unit{n}_default_use (the basic-unit marker, Man
    /// 2026-12-24), unit{n}_price_sale for any n (English
    /// headers; all-empty columns are omitted by the generic
    /// pass below).</summary>
    internal static bool IsDynamicUnitField(string field)
        => Regex.IsMatch(field,
            @"^unit[1-9][0-9]*(_factor|_barcode|_default_use|_price_sale|_price_purchase|_price_half_wholesale|_price_wholesale|_price_special|_price_cost)?$",
            RegexOptions.IgnoreCase);

    private static (RptCol[] Columns, List<IReadOnlyDictionary<string, object?>> Rows)
        ExpandItemUnitColumns(
            RptCol[] columns,
            List<IReadOnlyDictionary<string, object?>> rows)
    {
        // Units are UNLIMITED: the sheet carries unit1..unitN where
        // N is the largest unit count among the exported items —
        // never a fixed five. Source is units_json; cards saved
        // before it fall back to the legacy unit1-5 columns, which
        // are then dropped from the sheet like units_json itself.
        var byField = columns.ToDictionary(
            c => c.HeaderTextKey, c => c.Key, StringComparer.OrdinalIgnoreCase);
        object? Cell(IReadOnlyDictionary<string, object?> row, string field)
            => byField.TryGetValue(field, out var key) &&
               row.TryGetValue(key, out var value) ? value : null;

        var parsed = rows.Select(row =>
        {
            var units = new List<Dictionary<string, object?>>();
            if (Cell(row, "units_json") is string json &&
                !string.IsNullOrWhiteSpace(json))
            {
                try
                {
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.ValueKind == JsonValueKind.Array)
                        foreach (var el in doc.RootElement.EnumerateArray())
                        {
                            var unit = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                            foreach (var prop in el.EnumerateObject())
                                unit[prop.Name] = prop.Value.ValueKind switch
                                {
                                    JsonValueKind.String => prop.Value.GetString(),
                                    JsonValueKind.Number => prop.Value.TryGetDecimal(out var d) ? d : null,
                                    _ => null
                                };
                            if (!string.IsNullOrWhiteSpace(
                                    Convert.ToString(unit.GetValueOrDefault("UnitName"),
                                        CultureInfo.InvariantCulture)))
                                units.Add(unit);
                        }
                }
                catch (JsonException ex)
                {
                    // Malformed units_json: report it (data defect),
                    // then fall back to the legacy columns below.
                    AppHost.Errors.Report(
                        ErrorCodes.NonFatalInternalFailure, ex,
                        "DataExportSvc.ExpandItemUnitColumns");
                }
            }
            if (units.Count == 0)
                for (var n = 1; n <= 5; n++)
                {
                    var name = Convert.ToString(Cell(row, $"unit{n}"),
                        CultureInfo.InvariantCulture)?.Trim();
                    if (string.IsNullOrWhiteSpace(name))
                        continue;
                    units.Add(new Dictionary<string, object?>
                    {
                        ["UnitName"] = name,
                        ["Factor"] = Cell(row, $"unit{n}_factor"),
                        ["Barcode"] = Cell(row, $"unit{n}_barcode"),
                        ["DefaultUse"] = Cell(row, $"unit{n}_default_use"),
                    });
                }
            return units;
        }).ToList();
        var maxUnits = parsed.Count == 0 ? 0 : parsed.Max(u => u.Count);

        var dynamicFields = new List<(string Field, RptColType Type, string JsonKey)>();
        for (var n = 1; n <= maxUnits; n++)
        {
            dynamicFields.Add(($"unit{n}", RptColType.Text, "UnitName"));
            dynamicFields.Add(($"unit{n}_factor", RptColType.FractionalNumber, "Factor"));
            dynamicFields.Add(($"unit{n}_barcode", RptColType.Text, "Barcode"));
            dynamicFields.Add(($"unit{n}_default_use", RptColType.Text, "DefaultUse"));
            dynamicFields.Add(($"unit{n}_price_sale", RptColType.Money, "PriceSale"));
            dynamicFields.Add(($"unit{n}_price_purchase", RptColType.Money, "PricePurchase"));
            dynamicFields.Add(($"unit{n}_price_half_wholesale", RptColType.Money, "PriceHalfWholesale"));
            dynamicFields.Add(($"unit{n}_price_wholesale", RptColType.Money, "PriceWholesale"));
            dynamicFields.Add(($"unit{n}_price_special", RptColType.Money, "PriceSpecial"));
            dynamicFields.Add(($"unit{n}_price_cost", RptColType.Money, "PriceCost"));
        }

        var kept = columns
            .Where(c => !c.HeaderTextKey.Equals("units_json", StringComparison.OrdinalIgnoreCase) &&
                        !Regex.IsMatch(c.HeaderTextKey,
                            @"^unit[1-5](_factor|_barcode|_default_use)?$",
                            RegexOptions.IgnoreCase))
            .ToList();
        var insertAt = kept.FindIndex(c =>
            c.HeaderTextKey.Equals("default_unit", StringComparison.OrdinalIgnoreCase));
        if (insertAt < 0) insertAt = kept.Count;
        var newColumns = new List<RptCol>(kept);
        var dynamicKeys = new List<string>();
        for (var i = 0; i < dynamicFields.Count; i++)
        {
            var key = $"UnitColumn{i + 1}";
            dynamicKeys.Add(key);
            newColumns.Insert(insertAt + i, new RptCol
            {
                Key = key,
                HeaderTextKey = dynamicFields[i].Field,
                Type = dynamicFields[i].Type,
                Width = 140
            });
        }
        var newRows = rows.Select((row, rowIndex) =>
        {
            var copy = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var column in kept)
                copy[column.Key] = row.TryGetValue(column.Key, out var v) ? v : null;
            for (var i = 0; i < dynamicFields.Count; i++)
            {
                var unitIndex = i / 11;
                var cell = unitIndex < parsed[rowIndex].Count
                    ? parsed[rowIndex][unitIndex].GetValueOrDefault(dynamicFields[i].JsonKey)
                    : null;
                // Marker values travel in English; "Both" is
                // written out so the sheet reads plainly, and
                // import normalizes it back to the stored key.
                if (dynamicFields[i].JsonKey == "DefaultUse"
                    && cell is string marker)
                    cell = MatUnitRow.NormalizeDefaultUse(marker) switch
                    {
                        "Sale" => "Sale",
                        "Purchase" => "Purchase",
                        "Both" => "Sale and Purchase",
                        _ => null
                    };
                copy[dynamicKeys[i]] = cell;
            }
            return (IReadOnlyDictionary<string, object?>)copy;
        }).ToList();
        return (newColumns.ToArray(), newRows);
    }

    internal static IReadOnlyList<string> GetItemCardExportFieldNames(
        string tableName,
        IEnumerable<string> availableFieldNames)
    {
        ArgumentNullException.ThrowIfNull(availableFieldNames);
        if (!tableName.Equals("items", StringComparison.OrdinalIgnoreCase))
            return availableFieldNames.ToArray();

        var available = new HashSet<string>(availableFieldNames, StringComparer.OrdinalIgnoreCase);
        var fields = ItemCardExportFields
            .Where(available.Contains)
            .ToList();
        // Units are UNLIMITED (owner 2026-12-18: 20+ units on one
        // item; the exported file capped at unit5 was a grave
        // error). units_json is read only to expand dynamic
        // unit6..unitN columns; it is never exported raw.
        if (available.Contains("units_json"))
            fields.Add("units_json");
        // Legacy unit1-5 columns are read ONLY as a fallback source
        // for cards saved before units_json; ExpandItemUnitColumns
        // drops them and emits dynamic unit1..unitN (N = max units
        // among exported items, never a fixed five).
        for (var n = 1; n <= 5; n++)
            foreach (var suffix in new[] { "", "_factor", "_barcode", "_default_use" })
                if (available.Contains($"unit{n}{suffix}"))
                    fields.Add($"unit{n}{suffix}");
        return fields;
    }


    public static async Task<ExcelImportPreview> PreviewExcelAsync(
        string path,
        DataExportOption option,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(option);
        var sheet = ReadExcelSheet(path);
        var marker = sheet.Headers.FirstOrDefault(header => header.StartsWith(DatasetIdentityPrefix, StringComparison.Ordinal));
        DatasetIdentity identity;
        var hasMarker = marker != null;
        IReadOnlyList<string> plainSkipped = [];
        if (hasMarker)
        {
            try
            {
                var bytes = Convert.FromBase64String(marker![DatasetIdentityPrefix.Length..]);
                identity = JsonSerializer.Deserialize<DatasetIdentity>(XptCry.Decrypt(bytes, XptCry.KindDatasetIdentity))
                    ?? throw new InvalidDataException("The workbook dataset identity is empty.");
            }
            catch (Exception ex) when (ex is FormatException or XptCry.XptCryException or JsonException)
            {
                throw new InvalidDataException("The workbook dataset identity is invalid.", ex);
            }
            identity = identity with
            {
                Key = NormalizeLegacyDatasetKey(identity.Key),
                Fields = identity.Fields.Select(NormalizeLegacyField).ToArray()
            };
        }
        else
        {
            var (plain, _, skipped) = await BuildPlainWorkbookIdentityAsync(sheet, option, ct);
            identity = plain;
            plainSkipped = skipped;
        }

        return await PreviewSheetAsync(sheet, identity, hasMarker, option, plainSkipped, ct);
    }

    private static async Task<ExcelImportPreview> PreviewSheetAsync(
        ExcelSheet sheet,
        DatasetIdentity identity,
        bool hasMarker,
        DataExportOption option,
        IReadOnlyList<string> plainSkipped,
        CancellationToken ct)
    {
        // Owner 2026-12-18: BEFORE inserting, check the file and
        // compare it against the database columns — matched, extra
        // columns with a database place, unknown columns, missing
        // required, duplicates, type/decimal errors. Nothing is
        // inserted until validation passes and the user confirms;
        // the insert itself is one transaction.
        var tableName = hasMarker ? identity.TableName : option.TableName;
        var errors = new List<string>();
        var matched = new List<string>();
        var extra = new List<string>();
        var unknown = new List<string>(plainSkipped);
        var missing = new List<string>();
        await using var connection = CreateConnection();
        await connection.OpenAsync(ct);
        var columns = await GetColumnNamesAsync(connection, tableName, ct);
        if (columns.Count == 0)
        {
            errors.Add($"Table '{tableName}' is not available in the current database.");
        }
        else
        {
            var declaredTypes = await GetColumnTypeMapAsync(connection, tableName, ct);
            var identityTypes = identity.Fields
                .Select((f, i) => (f, t: i < identity.Types.Length ? identity.Types[i] : "Text"))
                .ToDictionary(x => x.f, x => x.t, StringComparer.OrdinalIgnoreCase);
            var seenFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var mappings = new List<(int Index, string Header, string Field, string Type)>();
            for (var i = 0; i < sheet.Headers.Count; i++)
            {
                var header = sheet.Headers[i];
                if (string.IsNullOrWhiteSpace(header) ||
                    header.StartsWith(DatasetIdentityPrefix, StringComparison.Ordinal))
                    continue;
                var field = ResolveImportField(header, identity.Headers, identity.Fields, tableName)
                    ?? ResolveImportField(header, columns, columns, tableName);
                if (field == null)
                {
                    if (!unknown.Contains(header, StringComparer.OrdinalIgnoreCase))
                        unknown.Add(header);
                    continue;
                }
                if (!seenFields.Add(field))
                {
                    errors.Add($"Column '{header}' duplicates field '{field}'.");
                    continue;
                }
                var type = identityTypes.TryGetValue(field, out var identityType)
                    ? identityType
                    : declaredTypes.TryGetValue(field, out var declared)
                        ? declared
                        : IsDynamicUnitField(field) &&
                          (field.EndsWith("_factor", StringComparison.OrdinalIgnoreCase) ||
                           field.Contains("_price_", StringComparison.OrdinalIgnoreCase))
                            ? RptColType.FractionalNumber.ToString()
                            : RptColType.Text.ToString();
                mappings.Add((i, header, field, type));
                matched.Add(field);
                if (!identity.Fields.Contains(field, StringComparer.OrdinalIgnoreCase))
                    extra.Add($"{header} -> {field}");
            }
            var keyColumns = await GetPrimaryKeyColumnsAsync(connection, tableName, ct);
            foreach (var key in keyColumns)
                if (!seenFields.Contains(key))
                    missing.Add(key);
            if (IsItemsTable(tableName) && !seenFields.Contains("name"))
                missing.Add("name");
            // Type / decimal check of every cell before any insert.
            for (var r = 0; r < sheet.Rows.Count && errors.Count < 20; r++)
            {
                var row = sheet.Rows[r];
                if (row.All(string.IsNullOrWhiteSpace))
                    continue;
                foreach (var (index, header, field, type) in mappings)
                {
                    var cell = index < row.Count ? row[index] : null;
                    try { ParseExcelValue(cell, type); }
                    catch (InvalidDataException ex)
                    {
                        errors.Add($"Row {r + 2}, column '{header}' ({field}): {ex.Message}");
                        if (errors.Count >= 20) break;
                    }
                }
            }
        }

        return new ExcelImportPreview(
            hasMarker,
            identity.Key,
            tableName,
            sheet.Rows.Count(row => row.Any(cell => !string.IsNullOrWhiteSpace(cell))),
            matched,
            unknown,
            hasMarker && !string.Equals(identity.Key, option.Key, StringComparison.Ordinal))
        {
            ExtraColumns = extra,
            MissingRequired = missing,
            ValidationErrors = errors,
            PreviewHeaders = sheet.Headers
                .Where(h => !h.StartsWith(DatasetIdentityPrefix, StringComparison.Ordinal)).ToArray(),
            PreviewRows = sheet.Rows.Take(200).ToArray()
        };
    }

    // Legacy dataset keys from exports made before the
    // old product naming -> item rename; the signed identity in
    // such a file still imports into the renamed dataset.
    private static string NormalizeLegacyDatasetKey(string key) => key switch
    {
        "Products" => "Items",
        "ProductClasses" => "ItemClasses",
        "ProductAttributes" => "ItemAttributes",
        "ProductSuppliers" => "ItemSuppliers",
        "ProductBarcodes" => "ItemBarcodes",
        _ => key
    };

    private static string NormalizeLegacyField(string field)
        => field.StartsWith("material_", StringComparison.OrdinalIgnoreCase)
            ? "item_" + field["material_".Length..]
            : field;

    private static async Task<DataExportOption?> ResolveOptionByKeyAsync(string key, CancellationToken ct)
    {
        var options = await GetAvailableOptionsAsync(ct);
        var normalized = NormalizeLegacyDatasetKey(key);
        return options.FirstOrDefault(option => string.Equals(option.Key, normalized, StringComparison.Ordinal));
    }

    public static async Task<ExcelImportResult> ImportExcelAsync(
        string path,
        DataExportOption option,
        string companyCode,
        bool replaceMode = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(option);
        // Step 10 (DX-03): service-layer DATA.IMPORT gate — before any
        // file or database work. The dataset policy (PackageOnly /
        // EngineOwned refusal) is enforced in ImportRowsAsync against
        // the FINAL dataset, which can differ from the selection when a
        // marked workbook's identity is followed.
        DataExchangeGuard.RequireImportPermission("Excel dataset import");
        try
        {
            if (option.IsSystemInfo || FindSeed(option) == null)
                throw new InvalidOperationException("The selected dataset cannot be imported.");

            var selectedKey = option.Key;
            IReadOnlyList<string> plainSkipped = [];
            var sheet = ReadExcelSheet(path);
            var markerIndexes = sheet.Headers
                .Select((header, index) => (header, index))
                .Where(x => x.header.StartsWith(DatasetIdentityPrefix, StringComparison.Ordinal))
                .ToArray();
            if (markerIndexes.Length > 1)
                throw new InvalidDataException("This workbook contains more than one ShouTech dataset identity column.");

            DatasetIdentity identity;
            var identityColumnIndex = -1;
            if (markerIndexes.Length == 1)
            {
                identityColumnIndex = markerIndexes[0].index;
                try
                {
                    var marker = Convert.FromBase64String(markerIndexes[0].header[DatasetIdentityPrefix.Length..]);
                    var payload = XptCry.Decrypt(marker, XptCry.KindDatasetIdentity);
                    identity = JsonSerializer.Deserialize<DatasetIdentity>(payload)
                        ?? throw new InvalidDataException("The workbook dataset identity is empty.");
                }
                catch (Exception ex) when (ex is FormatException or XptCry.XptCryException or JsonException)
                {
                    throw new InvalidDataException("The workbook dataset identity is invalid.", ex);
                }

                if (identity.Version != DatasetIdentityVersion)
                    throw new InvalidDataException("This workbook was produced by a newer ShouTech export. Update the application before importing it.");

                var followed = !string.Equals(identity.Key, option.Key, StringComparison.Ordinal);
                if (followed)
                {
                    var resolved = await ResolveOptionByKeyAsync(identity.Key, ct);
                    if (resolved == null)
                        throw new InvalidDataException($"The workbook is a '{identity.Key}' export, and that dataset is not available in this database.");
                    option = resolved;
                }
            }
            else
            {
                (identity, sheet, var skipped) = await BuildPlainWorkbookIdentityAsync(sheet, option, ct);
                plainSkipped = skipped;
            }

            var rowsResult = await ImportRowsAsync(
                sheet, identity, option, companyCode, identityColumnIndex, replaceMode, ct);
            var result = rowsResult with
            {
                DataRows = sheet.Rows.Count(row => row.Any(cell => !string.IsNullOrWhiteSpace(cell))),
                MatchedColumns = rowsResult.MatchedColumns.Count > 0
                    ? rowsResult.MatchedColumns : identity.Fields,
                SkippedColumns = plainSkipped
                    .Concat(rowsResult.SkippedColumns)
                    .Concat(rowsResult.RejectedBalanceColumns.Select(c => $"{c} (balance - not imported)"))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray(),
                FollowedWorkbookIdentity = markerIndexes.Length == 1 &&
                    !string.Equals(identity.Key, selectedKey, StringComparison.Ordinal)
            };
            LogOp("ImportExcel",
                $"key={option.Key} | table={option.TableName} | mode={(replaceMode ? "Replace" : "Upsert")} | upserted={result.UpsertedRows} | deleted={result.DeletedRows} | company={companyCode} | file={path}");
            // Step 10 (DX-06): durable security-audit row for the import.
            await DataExchangeGuard.WriteImportAuditAsync(
                $"operation=Excel dataset import | dataset={option.Key} | table={option.TableName} | mode={(replaceMode ? "Replace" : "Upsert")} | upserted={result.UpsertedRows} | deleted={result.DeletedRows} | company={companyCode} | file={Path.GetFileName(path)} | rejectedBalanceColumns={(result.RejectedBalanceColumns.Count == 0 ? "-" : string.Join(",", result.RejectedBalanceColumns))}");
            return result;
        }
        catch (Exception ex)
        {
            LogError(
                $"ImportExcel failed | key={option.Key} | mode={(replaceMode ? "Replace" : "Upsert")} | company={companyCode} | file={path} | {ex.Message}",
                ex);
            throw;
        }
    }

    public static async Task<int> ImportEncryptedAsync(
        string path,
        DataExportOption option,
        string companyCode,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(option);
        // Step 10 (DX-03): the .shx path is an import like any other —
        // same DATA.IMPORT gate, same dataset policy, same audit.
        DataExchangeGuard.RequireImportPermission("Encrypted dataset import");
        if (option.IsSystemInfo || FindSeed(option) == null)
            throw new InvalidOperationException("The selected dataset cannot be imported.");

        if (!string.Equals(Path.GetExtension(path), ".shx", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Only .shx encrypted dataset files can be imported here.");
        var payload = XptCry.DecryptFromFile(path, XptCry.KindGenericData);
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        if (!root.TryGetProperty("report", out var reportElement) ||
            reportElement.GetString() != $"DataExport.{option.Key}")
            throw new InvalidDataException("The encrypted file belongs to a different dataset type.");

        var sourceColumns = root.GetProperty("columns").EnumerateArray().ToArray();
        var fields = sourceColumns.Select(column => column.GetProperty("HeaderTextKey").GetString()
            ?? throw new InvalidDataException("An encrypted dataset column has no field name.")).ToArray();
        var headers = fields.ToArray();
        var types = sourceColumns.Select(column => NormalizeEncryptedType(column.GetProperty("type").GetString())).ToArray();
        var identity = new DatasetIdentity(
            DatasetIdentityVersion, option.Key, option.TableName, headers, fields, types);
        var rows = new List<IReadOnlyList<string?>>();
        foreach (var sourceRow in root.GetProperty("rows").EnumerateArray())
        {
            var row = new string?[sourceColumns.Length];
            for (var i = 0; i < sourceColumns.Length; i++)
            {
                var value = sourceRow.GetProperty(sourceColumns[i].GetProperty("Key").GetString()!);
                row[i] = value.ValueKind switch
                {
                    JsonValueKind.Null => null,
                    JsonValueKind.String => value.GetString(),
                    JsonValueKind.Number => value.GetRawText(),
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    _ => throw new InvalidDataException("The encrypted dataset contains an unsupported cell value.")
                };
            }
            rows.Add(row);
        }

        var encResult = await ImportRowsAsync(new ExcelSheet(headers, rows), identity, option, companyCode, -1, replaceMode: false, ct);
        await DataExchangeGuard.WriteImportAuditAsync(
            $"operation=Encrypted dataset import | dataset={option.Key} | table={option.TableName} | mode=Upsert | upserted={encResult.UpsertedRows} | deleted=0 | company={companyCode} | file={Path.GetFileName(path)} | rejectedBalanceColumns={(encResult.RejectedBalanceColumns.Count == 0 ? "-" : string.Join(",", encResult.RejectedBalanceColumns))}");
        return encResult.UpsertedRows;
    }


    // ---- PDF data exchange (owner design 2026-12-23) ----
    // A DatWin PDF carries the dataset twice: rendered pages for
    // reading/printing, and an embedded data payload (this
    // attachment) that import reads back — never OCR/scraping.
    // Plain PDF payload is program-bound encrypted (XptCry), so it
    // opens in ShouTech on any device with the same program and is
    // unreadable outside it. Encrypted PDF additionally wraps the
    // payload with the package password (AES-256-GCM, PBKDF2) and
    // its pages show only a cover notice, so the data itself is
    // not readable without the password.

    private const string PdfPayloadMarker = "SHOUTECH-PDF-DATA\n";
    public const string PdfPayloadAttachmentName = "shoutech-data.bin";

    private sealed record PdfDataPayload(
        int Version, string Key, string TableName,
        string[] Headers, string[] Fields, string[] Types,
        string?[][] Rows);

    private sealed record PdfDataEnvelope(
        int Version, bool Encrypted, string Salt, string Nonce,
        string Tag, string Cipher);

    /// <summary>Builds the embedded attachment bytes for a PDF
    /// dataset export. Password null/empty = plain (program-bound)
    /// PDF; a password makes the encrypted PDF.</summary>
    public static byte[] CreatePdfPayload(
        DataExportOption option, XptServ.ExportModel model, string? password)
    {
        ArgumentNullException.ThrowIfNull(option);
        ArgumentNullException.ThrowIfNull(model);
        var fields = model.Columns.Select(c => c.HeaderTextKey).ToArray();
        var payload = new PdfDataPayload(
            1, option.Key, option.TableName,
            model.Columns.Select(c => XptServ.EnglishHeader(model, c)).ToArray(),
            fields,
            model.Columns.Select(c => c.Type.ToString()).ToArray(),
            model.Rows.Select(row => model.Columns.Select(c =>
                CellText(row.TryGetValue(c.Key, out var v) ? v : null)).ToArray()).ToArray());
        var plain = JsonSerializer.SerializeToUtf8Bytes(payload);
        PdfDataEnvelope envelope;
        if (string.IsNullOrEmpty(password))
        {
            envelope = new PdfDataEnvelope(1, false, "", "", "",
                Convert.ToBase64String(XptCry.Encrypt(plain, XptCry.KindPdfData)));
        }
        else
        {
            var enc = SteiCrypto.Encrypt(plain, password);
            envelope = new PdfDataEnvelope(1, true,
                Convert.ToBase64String(enc.Salt),
                Convert.ToBase64String(enc.Nonce),
                Convert.ToBase64String(enc.Tag),
                Convert.ToBase64String(enc.Cipher));
        }
        var body = JsonSerializer.SerializeToUtf8Bytes(envelope);
        var marker = System.Text.Encoding.ASCII.GetBytes(
            PdfPayloadMarker + body.Length.ToString("D10", CultureInfo.InvariantCulture) + "\n");
        return marker.Concat(body).ToArray();
    }

    private static string? CellText(object? value) => value switch
    {
        null => null,
        string text => text,
        decimal d => d.ToString(CultureInfo.InvariantCulture),
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        float f => f.ToString("R", CultureInfo.InvariantCulture),
        bool b => b ? "true" : "false",
        DateTime dt => dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        DateTimeOffset dto => dto.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString()
    };

    /// <summary>True when the PDF carries a ShouTech data payload
    /// (and whether that payload is password-encrypted).</summary>
    public static bool TryReadPdfPayloadInfo(string path, out bool encrypted)
    {
        encrypted = false;
        try
        {
            var envelope = ReadPdfEnvelope(path);
            encrypted = envelope.Encrypted;
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or JsonException)
        {
            return false;
        }
    }

    private static PdfDataEnvelope ReadPdfEnvelope(string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Only .pdf files can be imported as PDF datasets.");
        var all = File.ReadAllBytes(path);
        var marker = System.Text.Encoding.ASCII.GetBytes(PdfPayloadMarker);
        var at = all.AsSpan().IndexOf(marker);
        if (at < 0)
            throw new InvalidDataException(
                "This PDF carries no ShouTech data payload, so it cannot be imported. Export it from ShouTech as Excel, PDF or an encrypted file first.");
        var lengthStart = at + marker.Length;
        if (lengthStart + 11 > all.Length ||
            !int.TryParse(System.Text.Encoding.ASCII.GetString(all, lengthStart, 10),
                NumberStyles.None, CultureInfo.InvariantCulture, out var length) ||
            length <= 0 || lengthStart + 11 + length > all.Length)
            throw new InvalidDataException("The PDF data payload is damaged.");
        return JsonSerializer.Deserialize<PdfDataEnvelope>(
                all.AsSpan(lengthStart + 11, length))
            ?? throw new InvalidDataException("The PDF data payload is empty.");
    }

    private static PdfDataPayload OpenPdfPayload(string path, string? password)
    {
        var envelope = ReadPdfEnvelope(path);
        byte[] plain;
        if (!envelope.Encrypted)
        {
            plain = XptCry.Decrypt(
                Convert.FromBase64String(envelope.Cipher), XptCry.KindPdfData);
        }
        else
        {
            if (string.IsNullOrEmpty(password))
                throw new InvalidDataException(
                    "This is an encrypted PDF. Enter its package password, then check the file again.");
            try
            {
                plain = SteiCrypto.Decrypt(
                    Convert.FromBase64String(envelope.Cipher), password,
                    Convert.FromBase64String(envelope.Salt),
                    Convert.FromBase64String(envelope.Nonce),
                    Convert.FromBase64String(envelope.Tag));
            }
            catch (System.Security.Cryptography.CryptographicException ex)
            {
                throw new InvalidDataException(
                    "The encrypted PDF password is wrong or the file is damaged.", ex);
            }
        }
        var payload = JsonSerializer.Deserialize<PdfDataPayload>(plain)
            ?? throw new InvalidDataException("The PDF data payload is empty.");
        if (payload.Version != 1)
            throw new InvalidDataException(
                "This PDF was produced by a newer ShouTech export. Update the application before importing it.");
        return payload with { Key = NormalizeLegacyDatasetKey(payload.Key) };
    }

    private static (ExcelSheet Sheet, DatasetIdentity Identity) PdfSheet(PdfDataPayload payload)
        => (new ExcelSheet(payload.Headers,
                payload.Rows.Select(r => (IReadOnlyList<string?>)r).ToArray()),
            new DatasetIdentity(DatasetIdentityVersion, payload.Key, payload.TableName,
                payload.Headers, payload.Fields, payload.Types));

    /// <summary>Check an attached PDF against the database columns
    /// before any insert (same pre-check as Excel).</summary>
    public static async Task<ExcelImportPreview> PreviewPdfAsync(
        string path, DataExportOption option, string? password,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(option);
        var (sheet, identity) = PdfSheet(OpenPdfPayload(path, password));
        return await PreviewSheetAsync(sheet, identity, true, option, [], ct);
    }

    /// <summary>Import a DatWin PDF payload atomically through the
    /// same row engine (pre-check, extra columns, dynamic units)
    /// as Excel.</summary>
    public static async Task<ExcelImportResult> ImportPdfAsync(
        string path, DataExportOption option, string companyCode,
        string? password, bool replaceMode = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(option);
        DataExchangeGuard.RequireImportPermission("PDF dataset import");
        if (option.IsSystemInfo || FindSeed(option) == null)
            throw new InvalidOperationException("The selected dataset cannot be imported.");
        var selectedKey = option.Key;
        var (sheet, identity) = PdfSheet(OpenPdfPayload(path, password));
        if (!string.Equals(identity.Key, option.Key, StringComparison.Ordinal))
        {
            var resolved = await ResolveOptionByKeyAsync(identity.Key, ct);
            if (resolved == null)
                throw new InvalidDataException(
                    $"The PDF is a '{identity.Key}' export, and that dataset is not available in this database.");
            option = resolved;
        }
        var rowsResult = await ImportRowsAsync(
            sheet, identity, option, companyCode, -1, replaceMode, ct);
        var result = rowsResult with
        {
            DataRows = sheet.Rows.Count(row => row.Any(cell => !string.IsNullOrWhiteSpace(cell))),
            MatchedColumns = rowsResult.MatchedColumns.Count > 0
                ? rowsResult.MatchedColumns : identity.Fields,
            FollowedWorkbookIdentity =
                !string.Equals(identity.Key, selectedKey, StringComparison.Ordinal)
        };
        await DataExchangeGuard.WriteImportAuditAsync(
            $"operation=PDF dataset import | dataset={option.Key} | table={option.TableName} | mode={(replaceMode ? "Replace" : "Upsert")} | upserted={result.UpsertedRows} | deleted={result.DeletedRows} | company={companyCode} | file={Path.GetFileName(path)}");
        return result;
    }

    internal static Task<SteiResult> ExportDatasetPackageAsync(
        string path,
        string password,
        DataExportOption option,
        XptServ.ExportModel model,
        IProgress<(long done, long total)>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(option);
        var seed = FindSeed(option);
        if (option.IsSystemInfo || seed == null)
            throw new InvalidOperationException("The selected dataset cannot be exported as an importable package.");
        // A single-table package of transactional/balance data could
        // never be imported (DATA-4007) — do not mint a dead-end file
        // that looks like an exchange package. Excel/PDF reporting
        // export and the full company package remain available.
        if (seed.Policy != DatasetImportPolicy.Master)
            DataExchangeGuard.RequireSingleTableImportAllowed(option.Key, option.TableName, "STEI dataset export");

        var fields = model.Columns.Select(column => column.HeaderTextKey).ToArray();
        var rows = model.Rows.Select(row => (IReadOnlyDictionary<string, object?>)fields
            .Select((field, index) => new KeyValuePair<string, object?>(
                field,
                row.TryGetValue(model.Columns[index].Key, out var value) ? value : null))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase))
            .ToArray();
        return SteiSvc.ExportDatasetAsync(
            path, password, option.Key, option.TableName, rows, fields, progress, ct);
    }

    internal static Task<SteiResult> ImportDatasetPackageAsync(
        string path,
        string password,
        DataExportOption option,
        bool simulation = false,
        IProgress<(long done, long total)>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(option);
        var seed = FindSeed(option);
        if (option.IsSystemInfo || seed == null)
            throw new InvalidOperationException("The selected dataset cannot be imported from a package.");
        // Posting ownership (DATA-4007): policy from the catalog seed,
        // not the caller-supplied option. SteiSvc re-checks the table
        // against the master-data allowlist as defense in depth.
        if (seed.Policy != DatasetImportPolicy.Master)
            DataExchangeGuard.RequireSingleTableImportAllowed(option.Key, option.TableName);
        return SteiSvc.ImportDatasetAsync(
            path, password, option.Key, option.TableName, simulation, progress, ct);
    }

    public static string GetDatasetPackageFileName(DataExportOption option)
        // Step 10: every dataset gets its OWN package file name — the
        // previous family mapping collapsed distinct datasets onto one
        // name (all product-family datasets -> items.stei), inviting
        // accidental overwrites of a different dataset's package (DX-18).
        => $"{option.Key.ToLowerInvariant()}.stei";

    private static string NormalizeEncryptedType(string? type)
        => type switch
        {
            "Integer" => RptColType.WholeNumber.ToString(),
            "Decimal" => RptColType.FractionalNumber.ToString(),
            not null when Enum.TryParse<RptColType>(type, out var parsed) => parsed.ToString(),
            _ => throw new InvalidDataException("The encrypted dataset contains an unsupported column type.")
        };

    private static async Task<ExcelImportResult> ImportRowsAsync(
        ExcelSheet sheet,
        DatasetIdentity identity,
        DataExportOption option,
        string companyCode,
        int identityColumnIndex,
        bool replaceMode,
        CancellationToken ct)
    {
        // Step 10 dataset policy — the single choke point every
        // spreadsheet import flows through (Excel and .shx alike), so a
        // workbook whose identity redirects to another dataset cannot
        // bypass it. Transactional datasets refuse spreadsheet import
        // (DATA-4006) and single-table .stei import (DATA-4007);
        // engine-owned balance state changes only through posted
        // movements (DATA-4005). Replace mode inherits the same
        // rule: it is only ever offered to Master datasets.
        var policy = FindSeed(option)?.Policy
            ?? throw new InvalidOperationException("The selected dataset cannot be imported.");
        if (policy == DatasetImportPolicy.PackageOnly)
        {
            AppHost.Errors.Report(ErrorCodes.DocumentImportRequiresPackage, null,
                $"DataExportSvc.ImportRowsAsync | dataset={option.Key} | table={option.TableName}");
            throw new AppError(
                ErrorCodes.DocumentImportRequiresPackage,
                "Documents and journal entries cannot be imported from a spreadsheet or a single-table dataset package. Post the documents in ShouTech, or import a full company .stei package.");
        }
        if (policy == DatasetImportPolicy.EngineOwned)
        {
            AppHost.Errors.Report(ErrorCodes.BalanceImportNotAllowed, null,
                $"DataExportSvc.ImportRowsAsync | dataset={option.Key} | table={option.TableName}");
            throw new AppError(
                ErrorCodes.BalanceImportNotAllowed,
                "Balances and stock quantities cannot be imported from a spreadsheet or a single-table dataset package. They change only through posted stock movements.");
        }
        if (replaceMode && policy != DatasetImportPolicy.Master)
            throw new InvalidOperationException("Replace mode is only available for master-data datasets.");

        // Exports made before the item rename carry
        // legacy field names in the signed identity; map them
        // onto the renamed schema so those files still import.
        identity = identity with
        {
            Fields = identity.Fields.Select(NormalizeLegacyField).ToArray()
        };

        if (identity.Headers.Length == 0 ||
            identity.Headers.Length != identity.Fields.Length ||
            identity.Headers.Length != identity.Types.Length ||
            identity.Headers.Distinct(StringComparer.Ordinal).Count() != identity.Headers.Length)
            throw new InvalidDataException("The workbook dataset schema is invalid.");

        var visibleHeaders = sheet.Headers
            .Where((_, index) => index != identityColumnIndex)
            .ToArray();
        if (visibleHeaders.Any(string.IsNullOrWhiteSpace) ||
            visibleHeaders.Distinct(StringComparer.OrdinalIgnoreCase).Count() != visibleHeaders.Length)
            throw new InvalidDataException("The workbook contains empty or duplicate column headers.");

        await using var connection = CreateConnection();
        await connection.OpenAsync(ct);
        var tableNames = await GetTableNamesAsync(connection, ct);
        if (!tableNames.Contains(option.TableName))
            throw new InvalidOperationException("The dataset table is not available in the current database.");

        var columns = await GetColumnNamesAsync(connection, option.TableName, ct);
        var fieldNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < identity.Headers.Length; i++)
        {
            if ((!columns.Contains(identity.Fields[i], StringComparer.OrdinalIgnoreCase) &&
                 !(IsItemsTable(option.TableName) && IsDynamicUnitField(identity.Fields[i]))) ||
                !fieldNames.Add(identity.Fields[i]))
                throw new InvalidDataException("The workbook fields do not match the selected dataset.");
        }

        var keyColumns = await GetPrimaryKeyColumnsAsync(connection, option.TableName, ct);
        if (keyColumns.Count == 0 || keyColumns.Any(key => !identity.Fields.Contains(key, StringComparer.OrdinalIgnoreCase)))
            throw new InvalidDataException("The workbook does not contain the complete primary key required for a safe import.");

        var notNullColumns = await GetNotNullColumnNamesAsync(connection, option.TableName, ct);
        var isItemsImport = IsItemsTable(option.TableName);
        // Class cards + schema load before the transaction so the
        // per-row ensure below only runs enlisted commands.
        var importClassCards = isItemsImport
            ? await LoadClassCardsAsync(connection, companyCode, ct)
            : new List<ClassCard>();
        var classGroupColumns = isItemsImport &&
            tableNames.Any(t => t.Equals("item_groups", StringComparison.OrdinalIgnoreCase))
            ? await GetColumnNamesAsync(connection, "item_groups", ct)
            : new List<string>();
        var hasClassSequence = tableNames.Any(t =>
            t.Equals("item_group_sequences", StringComparison.OrdinalIgnoreCase));
        var ensuredClasses = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var companyId = await FindCompanyIdAsync(connection, companyCode, ct);
        var companyColumn = columns.FirstOrDefault(x =>
            x.Equals("company_id", StringComparison.OrdinalIgnoreCase) ||
            x.Equals("companyid", StringComparison.OrdinalIgnoreCase));
        // Legacy tenant tables store the company CODE in company_id; newer tables
        // store the internal companies.company_id. Keep this mapping explicit so an
        // import cannot silently write an internal numeric ID into a text code column.
        var companyScopeValue = IsCompanyCodeScopedTable(option.TableName)
            ? companyCode.Trim()
            : companyId;
        if (companyColumn != null && companyScopeValue == null)
            throw new InvalidOperationException("The active company could not be matched to the current database.");
        if (companyColumn == null && !IsCompanyIndependent(option.TableName))
            throw new InvalidOperationException("This dataset cannot be safely restricted to the active company, so it was not imported.");

        // The hidden dataset identity remains authoritative for the target
        // table, field set and value types, but visible Excel labels are editable.
        // Re-resolve each edited label against that trusted field set so users
        // can rename translated/business-facing headers without breaking import.
        var fieldTypes = identity.Fields
            .Select((field, i) => new { field, type = identity.Types[i] })
            .ToDictionary(x => x.field, x => x.type, StringComparer.OrdinalIgnoreCase);
        var headerToField = new Dictionary<string, (string field, string type)>(StringComparer.Ordinal);
        var matchedFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unknownColumns = new List<string>();
        var declaredTypes = await GetColumnTypeMapAsync(connection, option.TableName, ct);
        foreach (var header in visibleHeaders)
        {
            // Keep the encrypted identity authoritative for known exported
            // headers, while allowing users to remove columns or append
            // columns in Excel. Owner 2026-12-18: an added column that
            // has a place in the database is imported into its field
            // (mapped by header name); a column with no database home
            // is reported as skipped, never silently lost and never a
            // dead-end for the whole import. Duplicate mappings remain
            // an error to prevent ambiguous overwriting.
            var field = ResolveImportField(
                header, identity.Headers, identity.Fields, option.TableName)
                ?? ResolveImportField(header, columns, columns, option.TableName);
            if (field == null)
            {
                unknownColumns.Add(header);
                continue;
            }
            if (!matchedFields.Add(field))
                throw new InvalidDataException($"Column '{header}' maps more than once.");
            if (!fieldTypes.TryGetValue(field, out var type))
                type = declaredTypes.TryGetValue(field, out var declared)
                    ? declared
                    : IsDynamicUnitField(field) &&
                      (field.EndsWith("_factor", StringComparison.OrdinalIgnoreCase) ||
                       field.Contains("_price_", StringComparison.OrdinalIgnoreCase))
                        ? RptColType.FractionalNumber.ToString()
                        : RptColType.Text.ToString();
            headerToField.Add(header, (field, type));
        }
        if (unknownColumns.Count > 0)
            LogInfo($"Import skipped unknown columns | table={option.TableName} | columns={string.Join(",", unknownColumns)}");
        if (headerToField.Count == 0)
            throw new InvalidDataException("No editable columns in this workbook match the exported dataset.");

        var columnIndexes = sheet.Headers
            .Select((header, index) => (header, index))
            .Where(x => x.index != identityColumnIndex)
            .ToDictionary(x => x.header, x => x.index, StringComparer.Ordinal);
        var balanceColumns = BalanceColumnsByTable.TryGetValue(option.TableName, out var tableBalanceColumns)
            ? tableBalanceColumns
            : [];
        var rejectedBalanceColumns = new List<string>();
        await using var transaction = await connection.BeginTransactionAsync(ct);
        try
        {
            var processed = 0;
            var importedKeys = new List<string>();
            for (var rowIndex = 0; rowIndex < sheet.Rows.Count; rowIndex++)
            {
                ct.ThrowIfCancellationRequested();
                var sourceRow = sheet.Rows[rowIndex];
                if (identityColumnIndex >= 0 && identityColumnIndex < sourceRow.Count &&
                    !string.IsNullOrWhiteSpace(sourceRow[identityColumnIndex]))
                    throw new InvalidDataException("The hidden dataset identity column must not contain row data.");
                if (sourceRow.All(string.IsNullOrWhiteSpace))
                    continue;

                var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (var mapping in headerToField)
                {
                    var cellIndex = columnIndexes[mapping.Key];
                    var cell = cellIndex < sourceRow.Count ? sourceRow[cellIndex] : null;
                    object? parsed;
                    try
                    {
                        parsed = ParseExcelValue(cell, mapping.Value.type);
                    }
                    catch (InvalidDataException ex)
                    {
                        throw new InvalidDataException(
                            $"Column '{mapping.Value.field}' contains value '{cell}' but expects {mapping.Value.type}: {ex.Message}", ex);
                    }
                    values[mapping.Value.field] =
                        mapping.Value.field.Equals("name", StringComparison.OrdinalIgnoreCase)
                            ? parsed ?? string.Empty
                            : parsed;
                }

                // Item cards use one user-entered name in items.name.
                if (option.TableName.Equals("items", StringComparison.OrdinalIgnoreCase))
                {
                    if (!values.TryGetValue("name", out var canonicalName) ||
                        string.IsNullOrWhiteSpace(Convert.ToString(canonicalName, CultureInfo.InvariantCulture)))
                        throw new InvalidDataException("Product rows require a non-empty 'name' column.");
                }

                // Item cards: class_code / Class may carry a numeric
                // code (1/2/3 in the owner's file), a code, or a class
                // name. Find that class card — creating it in the
                // canonical item_groups kind='class' store when it
                // does not exist yet, inside this same transaction —
                // and link the item by the card CODE. Before this,
                // unknown values were stored verbatim with no class
                // card behind them, so the items directory and the
                // Class Card directory showed a flat list with no
                // class folders.
                if (isItemsImport && values.TryGetValue("class_code", out var classCell)
                    && classCell is not null
                    && !string.IsNullOrWhiteSpace(
                        Convert.ToString(classCell, CultureInfo.InvariantCulture)))
                    values["class_code"] = await EnsureImportedClassAsync(
                        connection, transaction, companyCode.Trim(), classCell,
                        importClassCards, ensuredClasses, classGroupColumns,
                        hasClassSequence, ct);

                // Unlimited units: rebuild units_json from the
                // dynamic unit{n} columns (any n), mirror the first
                // five into the legacy columns, and drop the
                // dynamic-only fields before the upsert.
                if (isItemsImport)
                {
                    ApplyImportedItemUnits(values);
                    NormalizeImportedItemStock(values);
                }
                // Picture travels as base64 text (Image Data header)
                // and is stored back as the item image blob.
                if (values.TryGetValue("image_data", out var imageCell) &&
                    imageCell is string imageText &&
                    !string.IsNullOrWhiteSpace(imageText))
                {
                    try { values["image_data"] = Convert.FromBase64String(imageText.Trim()); }
                    catch (FormatException ex)
                    {
                        throw new InvalidDataException(
                            "Column 'image_data' does not contain valid base64 image data.", ex);
                    }
                }

                // Blank cell + NOT NULL column: omit it (DEFAULT applies on insert,
                // existing value kept on update) instead of writing NULL.
                foreach (var column in notNullColumns)
                {
                    if (values.TryGetValue(column, out var cellValue) && cellValue is null &&
                        !keyColumns.Contains(column, StringComparer.OrdinalIgnoreCase))
                        values.Remove(column);
                }

                if (companyColumn != null)
                    values[companyColumn] = companyScopeValue!;

                // Party datasets are split by kind: a Customers import
                // can only ever write customer rows (Step 10 — before,
                // Customers and Suppliers were the same unfiltered
                // parties table on both the export and import sides).
                var forcedKind = PartyKindFor(option.Filter);
                if (forcedKind != null && columns.Contains("kind", StringComparer.OrdinalIgnoreCase))
                    values["kind"] = forcedKind;

                // Step 10 (DX-04): live balance columns are stripped —
                // reported, never written. The rest of the row (the
                // master data) still imports.
                foreach (var balanceColumn in balanceColumns)
                {
                    if (values.Remove(balanceColumn) && !rejectedBalanceColumns.Contains(balanceColumn))
                        rejectedBalanceColumns.Add(balanceColumn);
                }

                try
                {
                    ValidateDatasetRow(option, values);
                    processed += await UpsertExcelRowAsync(
                        connection, transaction, option.TableName, values, columns, keyColumns, ct);
                    if (replaceMode)
                        importedKeys.Add(BuildCompositeKey(values, keyColumns));
                }
                catch (Exception ex)
                {
                    LogError($"Import row failed | key={option.Key} | table={option.TableName} | sheetRow={rowIndex + 2} | {ex.Message}", ex);
                    throw new InvalidDataException($"Import stopped at spreadsheet row {rowIndex + 2}: {ex.Message}", ex);
                }
            }

            var deleted = 0;
            if (replaceMode)
            {
                // Database rows for this company that are absent from the file are removed.
                // Product/item tables prefer soft-delete (is_deleted) when the column exists.
                deleted = await DeleteRowsNotInImportAsync(
                    connection, transaction, option.TableName, keyColumns,
                    companyColumn, companyScopeValue, importedKeys, ct);
                LogInfo($"Replace cleanup | key={option.Key} | table={option.TableName} | upserted={processed} | removed={deleted} | company={companyCode}");
            }

            await transaction.CommitAsync(ct);
            return new ExcelImportResult(processed, deleted, replaceMode, option.Key, option.TableName)
            {
                MatchedColumns = headerToField.Values.Select(m => m.field).ToArray(),
                SkippedColumns = unknownColumns,
                RejectedBalanceColumns = rejectedBalanceColumns
            };
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>Service/non-stock rule on imported item rows: a
    /// Service or NonStock type (or the service flag) can never
    /// import as stocked — the three views are normalized together
    /// instead of letting the file persist an inconsistent triple
    /// (or tripping the database guard). Columns are stamped even
    /// when the file omitted them, because the database default
    /// for is_stocked is stocked.</summary>
    internal static void NormalizeImportedItemStock(
        Dictionary<string, object?> values)
    {
        static bool Flag(Dictionary<string, object?> row, string field)
        {
            if (!row.TryGetValue(field, out var value) || value is null) return false;
            return value switch
            {
                bool b => b,
                string s => s.Trim() is "1" or "true" or "True" or "TRUE",
                _ => Convert.ToDecimal(value, CultureInfo.InvariantCulture) != 0m
            };
        }

        var type = values.TryGetValue("item_type", out var rawType)
            ? Convert.ToString(rawType, CultureInfo.InvariantCulture)?.Trim()
            : null;
        var isService = Flag(values, "is_service");
        if (!ItemStockRule.IsNonStockType(type) && !isService)
            return;
        var (normalizedType, normalizedService, _) =
            ItemStockRule.Normalize(type, isService, Flag(values, "is_stocked"));
        values["item_type"] = normalizedType;
        values["is_service"] = normalizedService ? 1 : 0;
        values["is_stocked"] = 0;
    }

    internal static void ApplyImportedItemUnits(
        Dictionary<string, object?> values)
    {
        var unitFields = values.Keys
            .Where(IsDynamicUnitField)
            .ToList();
        if (unitFields.Count == 0)
            return;
        var max = unitFields
            .Select(f => int.Parse(
                Regex.Match(f, @"^unit([0-9]+)", RegexOptions.IgnoreCase).Groups[1].Value,
                CultureInfo.InvariantCulture))
            .Max();
        string Text(string field)
            => values.TryGetValue(field, out var v)
                ? Convert.ToString(v, CultureInfo.InvariantCulture)?.Trim() ?? string.Empty
                : string.Empty;
        decimal? Number(string field)
        {
            if (!values.TryGetValue(field, out var v) || v is null)
                return null;
            if (v is decimal d) return d;
            return decimal.TryParse(
                Convert.ToString(v, CultureInfo.InvariantCulture),
                NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)
                ? parsed : null;
        }
        var units = new List<Dictionary<string, object?>>();
        for (var n = 1; n <= max; n++)
        {
            var name = Text($"unit{n}");
            if (name.Length == 0)
                continue;
            units.Add(new Dictionary<string, object?>
            {
                ["LineNo"] = units.Count + 1,
                ["UnitName"] = name,
                ["Factor"] = Number($"unit{n}_factor"),
                ["Barcode"] = Text($"unit{n}_barcode"),
                ["DefaultUse"] = MatUnitRow.NormalizeDefaultUse(
                    Text($"unit{n}_default_use")),
                ["PriceSale"] = Number($"unit{n}_price_sale"),
                ["PricePurchase"] = Number($"unit{n}_price_purchase"),
                ["PriceHalfWholesale"] = Number($"unit{n}_price_half_wholesale"),
                ["PriceWholesale"] = Number($"unit{n}_price_wholesale"),
                ["PriceSpecial"] = Number($"unit{n}_price_special"),
                ["PriceCost"] = Number($"unit{n}_price_cost"),
            });
        }
        if (units.Count > 0)
        {
            values["units_json"] = JsonSerializer.Serialize(units);
            for (var n = 1; n <= 5; n++)
            {
                var unit = n <= units.Count ? units[n - 1] : null;
                values[$"unit{n}"] = unit?["UnitName"] ?? string.Empty;
                values[$"unit{n}_factor"] = unit?["Factor"] ?? 0m;
                values[$"unit{n}_barcode"] = unit?["Barcode"];
                values[$"unit{n}_default_use"] = unit?["DefaultUse"] ?? string.Empty;
            }
        }
        foreach (var field in unitFields)
        {
            var n = int.Parse(
                Regex.Match(field, @"^unit([0-9]+)", RegexOptions.IgnoreCase).Groups[1].Value,
                CultureInfo.InvariantCulture);
            // Legacy columns unit1-5 stay (name, factor,
            // barcode, basic-unit marker); everything beyond,
            // and per-unit prices, live only in units_json.
            if (n > 5 || field.Contains("_price_", StringComparison.OrdinalIgnoreCase))
                values.Remove(field);
        }
    }

    private static string BuildCompositeKey(Dictionary<string, object?> values, List<string> keyColumns)
    {
        var parts = new string[keyColumns.Count];
        for (var i = 0; i < keyColumns.Count; i++)
        {
            values.TryGetValue(keyColumns[i], out var value);
            parts[i] = value?.ToString() ?? string.Empty;
        }
        return string.Join("\u001f", parts);
    }

    private static async Task<int> DeleteRowsNotInImportAsync(
        DbConnection connection,
        DbTransaction transaction,
        string table,
        List<string> keyColumns,
        string? companyColumn,
        object? companyId,
        IReadOnlyList<string> keepKeys,
        CancellationToken ct)
    {
        if (keyColumns.Count == 0)
            return 0;

        // Replace cleanup must never run without an explicit company scope.
        // This also blocks accidental cross-company cleanup for shared/global tables.
        if (string.IsNullOrWhiteSpace(companyColumn) || companyId is null)
            throw new InvalidOperationException(
                $"Replace mode cannot safely remove missing rows from '{table}' without a verified company scope. Use upsert mode instead.");

        var columns = await GetColumnNamesAsync(connection, table, ct);
        var softCol = columns.FirstOrDefault(c => c.Equals("is_deleted", StringComparison.OrdinalIgnoreCase));
        if (softCol is null)
            throw new InvalidOperationException(
                $"Replace mode cannot remove missing rows from '{table}' because the table does not support soft deletion. Use upsert mode instead.");

        var deletedAtCol = columns.FirstOrDefault(c => c.Equals("deleted_at", StringComparison.OrdinalIgnoreCase));
        var keep = new HashSet<string>(keepKeys, StringComparer.Ordinal);

        await using var select = connection.CreateCommand();
        select.Transaction = transaction;
        var keySelect = string.Join(", ", keyColumns.Select(QuoteIdentifier));
        var where = new List<string>
        {
            $"{QuoteIdentifier(companyColumn!)} = @companyId",
            $"{QuoteIdentifier(softCol)} = {(DatabaseRuntime.IsPostgreSql() ? "FALSE" : "0")}"
        };
        var companyParameter = select.CreateParameter();
        companyParameter.ParameterName = "@companyId";
        companyParameter.Value = companyId;
        select.Parameters.Add(companyParameter);

        select.CommandText =
            $"SELECT {keySelect} FROM {QuoteIdentifier(table)}" +
            (where.Count == 0 ? string.Empty : " WHERE " + string.Join(" AND ", where));

        var toRemove = new List<object?[]>();
        await using (var reader = await select.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                var parts = new string[keyColumns.Count];
                var raw = new object?[keyColumns.Count];
                for (var i = 0; i < keyColumns.Count; i++)
                {
                    raw[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                    parts[i] = raw[i]?.ToString() ?? string.Empty;
                }
                if (!keep.Contains(string.Join("\u001f", parts)))
                    toRemove.Add(raw);
            }
        }

        var deleted = 0;
        foreach (var rawKeys in toRemove)
        {
            await using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            var predicates = new List<string>();
            for (var i = 0; i < keyColumns.Count; i++)
            {
                var name = $"@k{i}";
                predicates.Add($"{QuoteIdentifier(keyColumns[i])} = {name}");
                var p = cmd.CreateParameter();
                p.ParameterName = name;
                p.Value = rawKeys[i] ?? DBNull.Value;
                cmd.Parameters.Add(p);
            }
            predicates.Add($"{QuoteIdentifier(companyColumn!)} = @companyId");
            var removeCompanyParameter = cmd.CreateParameter();
            removeCompanyParameter.ParameterName = "@companyId";
            removeCompanyParameter.Value = companyId;
            cmd.Parameters.Add(removeCompanyParameter);

            {
                var deletedByCol = columns.FirstOrDefault(c => c.Equals("deleted_by", StringComparison.OrdinalIgnoreCase));
                var sets = new List<string>
                {
                    $"{QuoteIdentifier(softCol)} = {(DatabaseRuntime.IsPostgreSql() ? "TRUE" : "1")}"
                };
                if (deletedAtCol != null)
                    sets.Add($"{QuoteIdentifier(deletedAtCol)} = @deletedAt");
                if (deletedByCol != null)
                    sets.Add($"{QuoteIdentifier(deletedByCol)} = @deletedBy");
                cmd.CommandText =
                    $"UPDATE {QuoteIdentifier(table)} SET {string.Join(", ", sets)} WHERE {string.Join(" AND ", predicates)}";
                if (deletedAtCol != null)
                {
                    var pAt = cmd.CreateParameter();
                    pAt.ParameterName = "@deletedAt";
                    pAt.Value = AppClock.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                    cmd.Parameters.Add(pAt);
                }
                if (deletedByCol != null)
                {
                    var pBy = cmd.CreateParameter();
                    pBy.ParameterName = "@deletedBy";
                    pBy.Value = AppState.CurrentUser?.Username ?? AppState.CurrentUser?.FullName ?? "system";
                    cmd.Parameters.Add(pBy);
                }
            }

            deleted += await cmd.ExecuteNonQueryAsync(ct);
        }

        return deleted;
    }

    private static void ValidateDatasetRow(

        DataExportOption option,
        IReadOnlyDictionary<string, object?> row)
    {
        if ((option.Filter is DataExportFilter.Sales or DataExportFilter.Returns) &&
            (option.TableName.Equals("pos_transactions", StringComparison.OrdinalIgnoreCase) ||
             option.TableName.Equals("postransactions", StringComparison.OrdinalIgnoreCase)))
        {
            var type = GetRowValue(row, "transaction_type")?.ToString() ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(type) && IsReturnType(type) != (option.Filter == DataExportFilter.Returns))
                throw new InvalidDataException("This row's transaction type does not match the selected sales/returns dataset.");
        }

        if (option.Filter == DataExportFilter.OpeningStock &&
            option.TableName.Contains("stock", StringComparison.OrdinalIgnoreCase))
        {
            var type = GetRowValue(row, "movement_type")?.ToString() ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(type) && !IsOpeningStockType(type))
                throw new InvalidDataException("This movement is not an opening-stock record.");
        }

        // Step 10: a row must belong to the dataset's own slice — a
        // sales-returns workbook cannot carry a sales-invoice row, and a
        // Customers workbook cannot carry a supplier row.
        var docKinds = DocKindsFor(option.Filter);
        if (docKinds.Length > 0)
        {
            var docKind = GetRowValue(row, "doc_kind")?.ToString() ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(docKind) &&
                !docKinds.Contains(docKind.Trim(), StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("This row's document kind does not match the selected dataset.");
        }

        if (option.TableName.Equals("sales_documents", StringComparison.OrdinalIgnoreCase)
            || option.TableName.Equals("purchase_documents", StringComparison.OrdinalIgnoreCase))
        {
            var invoiceKind = GetRowValue(row, "doc_kind")?.ToString();
            if (InvoiceTotalGuard.RequiresPositiveTotal(invoiceKind))
            {
                var totalValue = GetRowValue(row, "grand_total");
                if (totalValue is null
                    || !decimal.TryParse(Convert.ToString(totalValue, CultureInfo.InvariantCulture),
                        NumberStyles.Number, CultureInfo.InvariantCulture, out var invoiceTotal))
                    throw new InvalidDataException(
                        "An imported financial invoice must carry a numeric grand_total.");
                InvoiceTotalGuard.RequirePositiveTotal(
                    invoiceKind, invoiceTotal, GetRowValue(row, "doc_no")?.ToString());
            }
        }

        var partyKind = PartyKindFor(option.Filter);
        if (partyKind != null)
        {
            var kind = GetRowValue(row, "kind")?.ToString() ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(kind) &&
                !kind.Trim().Equals(partyKind, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("This row's party kind does not match the selected dataset.");
        }
    }

    private static object? GetRowValue(IReadOnlyDictionary<string, object?> row, string column)
        => row.FirstOrDefault(x => x.Key.Equals(column, StringComparison.OrdinalIgnoreCase)).Value;

    private static bool IsReturnType(string value)
    {
        var normalized = value.ToLowerInvariant();
        return normalized.Contains("return", StringComparison.Ordinal) ||
            normalized.Contains("refund", StringComparison.Ordinal);
    }

    private static bool IsOpeningStockType(string value)
        => value.Contains("open", StringComparison.OrdinalIgnoreCase);

    private const string DatasetIdentityPrefix = "__SHOUTECH_DATASET_V1__:";
    private const int DatasetIdentityVersion = 1;

    private static string CreateDatasetIdentityHeader(
        DataExportOption option,
        IReadOnlyList<RptCol> columns,
        Dictionary<string, string> translatedHeaders)
    {
        var identity = new DatasetIdentity(
            DatasetIdentityVersion,
            option.Key,
            option.TableName,
            columns.Select(c => translatedHeaders.TryGetValue(c.HeaderTextKey, out var label) ? label : c.HeaderTextKey).ToArray(),
            columns.Select(c => c.HeaderTextKey).ToArray(),
            columns.Select(c => c.Type.ToString()).ToArray());
        var encrypted = XptCry.Encrypt(
            JsonSerializer.SerializeToUtf8Bytes(identity),
            XptCry.KindDatasetIdentity);
        return DatasetIdentityPrefix + Convert.ToBase64String(encrypted);
    }

    private static XptServ.ExportModel BuildSystemInfoModel(
        DataExportOption option,
        string companyCode,
        string companyName,
        string generatedBy)
    {
        var connectionString = DatabaseRuntime.GetConnectionString();
        var databaseName = DatabaseRuntime.IsSqlite()
            ? Path.GetFileName(DatabaseRuntime.GetSqliteDataSource(connectionString ?? string.Empty) ?? "-")
            : DatabaseRuntime.IsPostgreSql()
                ? new NpgsqlConnectionStringBuilder(connectionString).Database ?? "-"
                : "-";
        var safeCompanyCode = new string(companyCode
            .Select(character => Path.GetInvalidFileNameChars().Contains(character) ? '_' : character)
            .ToArray()).Trim('.');
        var backupDirectory = AppPaths.CompanyBackup(
            string.IsNullOrWhiteSpace(safeCompanyCode) ? "default" : safeCompanyCode);
        var backupCount = Directory.Exists(backupDirectory)
            ? Directory.EnumerateFiles(backupDirectory, "*", SearchOption.TopDirectoryOnly).Count()
            : 0;
        var values = new object?[]
        {
            companyCode,
            companyName,
            databaseName,
            DatabaseRuntime.GetProvider(),
            backupCount,
            Environment.UserName,
            AppClock.LocalNow
        };
        var fields = new[] { "CompanyCode", "CompanyName", "DatabaseName", "Provider", "BackupCount", "User", "GeneratedAt" };
        var columns = fields.Select((field, index) => new RptCol
        {
            Key = $"Column{index + 1}",
            HeaderTextKey = field,
            Type = index == 4 ? RptColType.WholeNumber : index == 6 ? RptColType.DateTime : RptColType.Text,
            Width = 150
        }).ToArray();
        var row = columns.Select((column, index) => (column.Key, values[index]))
            .ToDictionary(x => x.Key, x => x.Item2, StringComparer.Ordinal);
        var labels = fields.ToDictionary(
            field => field,
            field => Humanize(field),
            StringComparer.Ordinal);

        return new XptServ.ExportModel
        {
            ReportKey = "DataExport.SystemInfo",
            Title = option.DisplayName,
            FileName = $"ShouTech_{option.Key}",
            CompanyName = companyName,
            GeneratedBy = generatedBy,
            FilterSummary = "1 record",
            Columns = columns,
            Rows = [row],
            Rtl = false,
            Translate = key => labels.TryGetValue(key, out var label) ? label : key,
            TranslateIsEnglish = true
        };
    }

    // Issue 41 — malformed/oversized workbook refusal. An .xlsx is a
    // zip of XML: without bounds a crafted file (zip bomb, a cell
    // reference at column ZZZZZZ allocating a giant row array, a
    // million-row sheet) hangs or OOMs the import on the user's
    // machine. Limits are far above any real dataset export (items
    // with twenty units are ~150 columns) and refuse with a clear
    // localized message instead of a freeze.
    internal const long MaxWorkbookFileBytes = 128L * 1024 * 1024;
    internal const long MaxWorkbookEntryBytes = 256L * 1024 * 1024;
    internal const int MaxWorkbookRows = 1_000_000;
    internal const int MaxWorkbookColumns = 1024;
    internal const int MaxWorkbookCellChars = 100_000;

    // Issue 41: imported workbook XML is untrusted — DTDs (entity
    // expansion / external entities) are prohibited and no resolver
    // may reach the filesystem or network.
    private static XDocument LoadWorkbookXml(Stream stream)
    {
        var settings = new System.Xml.XmlReaderSettings
        {
            DtdProcessing = System.Xml.DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxWorkbookEntryBytes
        };
        using var reader = System.Xml.XmlReader.Create(stream, settings);
        return XDocument.Load(reader);
    }

    private static InvalidDataException WorkbookTooLarge(string detail)
        => new(AppHost.Localization.GetString(
            "DataExchange.ImportTooLarge",
            "The workbook is too large or malformed to import safely.")
            + " (" + detail + ")");

    private static ExcelSheet ReadExcelSheet(string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".xlsx", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Only .xlsx workbooks can be imported as editable datasets.");
        if (new FileInfo(path).Length > MaxWorkbookFileBytes)
            throw WorkbookTooLarge("file");

        using var archive = ZipFile.OpenRead(path);
        var sheetEntry = archive.GetEntry("xl/worksheets/sheet1.xml")
            ?? throw new InvalidDataException("The workbook does not contain a first worksheet.");
        if (sheetEntry.Length > MaxWorkbookEntryBytes)
            throw WorkbookTooLarge("worksheet");
        var sharedStrings = ReadSharedStrings(archive);
        using var stream = sheetEntry.Open();
        var document = LoadWorkbookXml(stream);
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var rows = document.Root?.Element(ns + "sheetData")?.Elements(ns + "row").ToArray()
            ?? throw new InvalidDataException("The workbook worksheet is empty.");
        if (rows.Length > MaxWorkbookRows)
            throw WorkbookTooLarge("rows");
        var matrix = new List<IReadOnlyList<string?>>();
        foreach (var row in rows)
        {
            var cells = new Dictionary<int, string?>();
            foreach (var cell in row.Elements(ns + "c"))
            {
                var reference = (string?)cell.Attribute("r")
                    ?? throw new InvalidDataException("A workbook cell has no column reference.");
                var index = ExcelColumnIndex(reference);
                if (index >= MaxWorkbookColumns)
                    throw WorkbookTooLarge("columns");
                var type = (string?)cell.Attribute("t");
                var value = type switch
                {
                    "inlineStr" => string.Concat(cell.Element(ns + "is")?.Descendants(ns + "t").Select(x => x.Value) ?? []),
                    "s" => SharedStringValue(cell.Element(ns + "v")?.Value, sharedStrings),
                    "b" => cell.Element(ns + "v")?.Value == "1" ? "true" : "false",
                    _ => cell.Element(ns + "v")?.Value
                };
                if (value is { Length: > MaxWorkbookCellChars })
                    throw WorkbookTooLarge("cell");
                cells[index] = value;
            }

            var width = cells.Count == 0 ? 0 : cells.Keys.Max() + 1;
            var values = new string?[width];
            foreach (var pair in cells)
                values[pair.Key] = pair.Value;
            matrix.Add(values);
        }

        if (matrix.Count == 0 || matrix[0].Count == 0)
            throw new InvalidDataException("The workbook header row is missing.");

        var header = matrix[0].Select(x => x?.Trim() ?? string.Empty).ToArray();
        var last = header.Length - 1;
        while (last >= 0 && string.IsNullOrWhiteSpace(header[last]))
            last--;
        if (last < 0)
            throw new InvalidDataException("The workbook header row is missing.");
        header = header.Take(last + 1).ToArray();
        if (header.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException("The workbook header row contains an empty column name.");

        var body = matrix.Skip(1).Select(row =>
        {
            var values = new string?[header.Length];
            for (var i = 0; i < header.Length && i < row.Count; i++)
                values[i] = row[i];
            return (IReadOnlyList<string?>)values;
        }).ToArray();
        return new ExcelSheet(header, body);
    }

    private static string[] ReadSharedStrings(ZipArchive archive)
    {
        var entry = archive.GetEntry("xl/sharedStrings.xml");
        if (entry == null)
            return Array.Empty<string>();
        if (entry.Length > MaxWorkbookEntryBytes)
            throw WorkbookTooLarge("shared strings");

        using var stream = entry.Open();
        var document = LoadWorkbookXml(stream);
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var strings = document.Root?.Elements(ns + "si")
            .Select(si => string.Concat(si.Descendants(ns + "t").Select(t => t.Value)))
            .ToArray() ?? [];
        if (strings.Any(s => s.Length > MaxWorkbookCellChars))
            throw WorkbookTooLarge("cell");
        return strings;
    }

    private static string? SharedStringValue(string? indexText, string[] sharedStrings)
    {
        if (!int.TryParse(indexText, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ||
            index < 0 || index >= sharedStrings.Length)
            throw new InvalidDataException("The workbook contains an invalid shared-string reference.");
        return sharedStrings[index];
    }

    private static int ExcelColumnIndex(string cellReference)
    {
        var value = 0;
        var foundColumn = false;
        foreach (var character in cellReference)
        {
            var upper = char.ToUpperInvariant(character);
            if (upper is < 'A' or > 'Z')
                break;
            foundColumn = true;
            value = value * 26 + (upper - 'A' + 1);
            // Refuse far-out columns before the accumulator can
            // overflow on a crafted reference like ZZZZZZZZZZ1.
            if (value > MaxWorkbookColumns)
                throw WorkbookTooLarge("columns");
        }
        if (!foundColumn)
            throw new InvalidDataException($"Invalid Excel cell reference: {cellReference}.");
        return value - 1;
    }

    private static object? ParseExcelValue(string? value, string type)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        if (!Enum.TryParse<RptColType>(type, out var columnType))
            throw new InvalidDataException("The workbook contains an unsupported data type.");

        return columnType switch
        {
            RptColType.WholeNumber => long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole)
                ? whole
                : throw new InvalidDataException($"'{value}' is not a valid whole number."),
            RptColType.FractionalNumber or RptColType.Money => ParseDecimalValue(value),
            RptColType.Boolean => value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1"
                ? true
                : value.Equals("false", StringComparison.OrdinalIgnoreCase) || value == "0"
                    ? false
                    : throw new InvalidDataException($"'{value}' is not a valid Boolean value."),
            RptColType.Date or RptColType.DateTime => DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var date)
                ? date
                : value,
            _ => value
        };
    }

    private static decimal ParseDecimalValue(string value)
    {
        if (!decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var number))
            throw new InvalidDataException($"'{value}' is not a valid invariant-culture number.");

        // Owner 2026-12-18: binary-float artifacts exported by
        // older builds (2305.7199999999998 for 2305.72) must not
        // dead-end import; normalize to the field scale (6 dp,
        // half away from zero).
        var scale = (decimal.GetBits(number)[3] >> 16) & 0x7F;
        return scale > 6
            ? decimal.Round(number, 6, MidpointRounding.AwayFromZero)
            : number;
    }

    /// <summary>
    /// Accepts a plain .xlsx whose first row uses database column names,
    /// exported headers, or the same names with spaces instead of underscores.
    /// Columns that do not match the selected table are dropped.
    /// </summary>
    private static async Task<(DatasetIdentity Identity, ExcelSheet Sheet, IReadOnlyList<string> Skipped)> BuildPlainWorkbookIdentityAsync(
        ExcelSheet sheet,
        DataExportOption option,
        CancellationToken ct)
        => await BuildPlainWorkbookIdentityAsync(sheet, option, allowPromoteHeader: true, ct: ct);

    private static async Task<(DatasetIdentity Identity, ExcelSheet Sheet, IReadOnlyList<string> Skipped)> BuildPlainWorkbookIdentityAsync(
        ExcelSheet sheet,
        DataExportOption option,
        bool allowPromoteHeader,
        CancellationToken ct)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(ct);
        var columns = await GetColumnNamesAsync(connection, option.TableName, ct);
        var types = await GetColumnTypeMapAsync(connection, option.TableName, ct);
        if (columns.Count == 0)
            throw new InvalidOperationException("The selected dataset table has no columns.");

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var keepIndexes = new List<int>();
        var headers = new List<string>();
        var fields = new List<string>();
        var typeNames = new List<string>();
        for (var i = 0; i < sheet.Headers.Count; i++)
        {
            var header = sheet.Headers[i];
            var match = MatchImportColumn(header, columns, option.TableName);
            if (match == null || !used.Add(match))
                continue;
            keepIndexes.Add(i);
            headers.Add(header);
            fields.Add(match);
            typeNames.Add(types.TryGetValue(match, out var columnType)
                ? columnType
                : RptColType.Text.ToString());
        }

        if (fields.Count == 0 && allowPromoteHeader && sheet.Rows.Count > 0)
        {
            var promoted = sheet.Rows[0].Select(cell => cell?.Trim() ?? string.Empty).ToList();
            while (promoted.Count > 0 && string.IsNullOrWhiteSpace(promoted[^1]))
                promoted.RemoveAt(promoted.Count - 1);
            if (promoted.Count > 0 && promoted.All(name => !string.IsNullOrWhiteSpace(name)))
            {
                var rest = sheet.Rows.Skip(1).ToArray();
                return await BuildPlainWorkbookIdentityAsync(
                    new ExcelSheet(promoted, rest), option, allowPromoteHeader: false, ct: ct);
            }
        }

        if (fields.Count == 0)
            throw new InvalidDataException(
                "No columns in this Excel file match the selected dataset. Put the database column names (or a ShouTech export header row) in the first row, then import again.");

        var rows = new List<IReadOnlyList<string?>>(sheet.Rows.Count);
        foreach (var source in sheet.Rows)
        {
            var values = new string?[keepIndexes.Count];
            for (var i = 0; i < keepIndexes.Count; i++)
            {
                var index = keepIndexes[i];
                values[i] = index < source.Count ? source[index] : null;
            }
            rows.Add(values);
        }

        var identity = new DatasetIdentity(
            DatasetIdentityVersion,
            option.Key,
            option.TableName,
            headers.ToArray(),
            fields.ToArray(),
            typeNames.ToArray());
        var skipped = new List<string>();
        for (var i = 0; i < sheet.Headers.Count; i++)
        {
            if (!keepIndexes.Contains(i) && !string.IsNullOrWhiteSpace(sheet.Headers[i]))
                skipped.Add(sheet.Headers[i]);
        }
        return (identity, new ExcelSheet(headers, rows), skipped);
    }

    internal static string? ResolveImportField(
        string header,
        IReadOnlyList<string> exportedHeaders,
        IReadOnlyList<string> fields,
        string tableName)
    {
        if (exportedHeaders.Count != fields.Count)
            throw new InvalidDataException("The workbook dataset schema is invalid.");

        var identityHeaderIndex = -1;
        for (var i = 0; i < exportedHeaders.Count; i++)
        {
            if (string.Equals(exportedHeaders[i], header, StringComparison.OrdinalIgnoreCase))
            {
                identityHeaderIndex = i;
                break;
            }
        }

        return identityHeaderIndex >= 0
            ? fields[identityHeaderIndex]
            : MatchImportColumn(header, fields, tableName);
    }

    private static string? MatchImportColumn(
        string header,
        IReadOnlyList<string> columns,
        string tableName)
    {
        if (string.IsNullOrWhiteSpace(header))
            return null;

        static string Compact(string value)
            => new string(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

        // Item-card exports intentionally use business-facing labels
        // ("Internal ID", "Item No") instead of the physical database names.
        // The encrypted workbook marker normally preserves this mapping, but
        // Excel editors and third-party spreadsheet tools may remove that
        // hidden marker when a user edits/saves the workbook. Keep a stable
        // fallback mapping so the exported workbook remains editable/importable.
        if (tableName.Equals("items", StringComparison.OrdinalIgnoreCase))
        {
            var alias = Compact(header);
            var target = alias switch
            {
                "internalid" or "itemid" or "materialid" or "clsid" or "id" => "item_id",
                "itemno" or "itemnumber" or "itemcode" or "itemnumbercode" => "code",
                // Export header is "Class" (الصنف); the column is
                // class_code. "Category" is the retired label in
                // older owner files and still imports.
                "class" or "category" or "classcode" => "class_code",
                "itemsgroupcode" or "itmgrpcode" or "groupcode" => "group_code",
                _ => null
            };
            if (target != null)
            {
                var actual = columns.FirstOrDefault(column =>
                    column.Equals(target, StringComparison.OrdinalIgnoreCase));
                if (actual != null)
                    return actual;
            }
        }

        if (tableName.Equals("items", StringComparison.OrdinalIgnoreCase))
        {
            var compact = Compact(header);
            var unitMatch = Regex.Match(compact,
                @"^unit([1-9][0-9]*)(factor|barcode|defaultuse|pricesale|pricepurchase|pricehalfwholesale|pricewholesale|pricespecial|pricedistributor|pricecost|pricesupplier|priceretail)?$");
            if (unitMatch.Success)
            {
                var suffix = unitMatch.Groups[2].Value switch
                {
                    "factor" => "_factor",
                    "barcode" => "_barcode",
                    "defaultuse" => "_default_use",
                    "pricesale" => "_price_sale",
                    "pricepurchase" => "_price_purchase",
                    "pricehalfwholesale" => "_price_half_wholesale",
                    "pricewholesale" => "_price_wholesale",
                    "pricespecial" => "_price_special",
                    "pricecost" => "_price_cost",
                    _ => string.Empty
                };
                return $"unit{unitMatch.Groups[1].Value}{suffix}";
            }
        }

        var compactHeader = Compact(header);
        var snakeHeader = Compact(ToSnakeCase(header.Replace(' ', '_')));
        foreach (var column in columns)
        {
            if (string.Equals(column, header, StringComparison.OrdinalIgnoreCase))
                return column;
            var compactColumn = Compact(column);
            if (compactColumn.Length > 0 &&
                (compactColumn == compactHeader || compactColumn == snakeHeader ||
                 compactColumn == Compact(Humanize(column)) && compactColumn == compactHeader))
                return column;
            if (string.Equals(Humanize(column), header.Trim(), StringComparison.OrdinalIgnoreCase))
                return column;
        }
        return null;
    }

    private static async Task<Dictionary<string, string>> GetColumnTypeMapAsync(
        DbConnection connection,
        string table,
        CancellationToken ct)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (DatabaseRuntime.IsSqlite())
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"PRAGMA table_info({QuoteIdentifier(table)})";
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                map[reader.GetString(1)] = MapStorageType(reader.IsDBNull(2) ? null : reader.GetString(2));
        }
        else
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT column_name, data_type
                FROM information_schema.columns
                WHERE table_schema = current_schema() AND table_name = @table
                """;
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@table";
            parameter.Value = table;
            command.Parameters.Add(parameter);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                map[reader.GetString(0)] = MapStorageType(reader.GetString(1));
        }

        // SQLite stores Boolean flags as INTEGER. Apply the same
        // language-neutral column conventions to both providers.
        foreach (var column in map.Keys.ToArray())
        {
            if (IsBooleanColumnName(column))
                map[column] = RptColType.Boolean.ToString();
        }

        return map;
    }

    /// <summary>Declared column defaults (null = no default / nullable
    /// empty). Export uses it to omit all-zero columns only where the
    /// default restores the same value on import.</summary>
    private static async Task<Dictionary<string, string?>> GetColumnDefaultMapAsync(
        DbConnection connection,
        string table,
        CancellationToken ct)
    {
        var map = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        await using var command = connection.CreateCommand();
        if (DatabaseRuntime.IsSqlite())
        {
            command.CommandText = $"PRAGMA table_info({QuoteIdentifier(table)})";
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                map[reader.GetString(1)] = reader.IsDBNull(4) ? null : reader.GetString(4);
        }
        else
        {
            command.CommandText = """
                SELECT column_name, column_default
                FROM information_schema.columns
                WHERE table_schema = current_schema() AND table_name = @table
                """;
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@table";
            parameter.Value = table;
            command.Parameters.Add(parameter);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                map[reader.GetString(0)] = reader.IsDBNull(1) ? null : reader.GetString(1);
        }
        return map;
    }

    private static bool IsBooleanColumnName(string columnName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(columnName);
        return columnName.StartsWith("is_", StringComparison.OrdinalIgnoreCase) ||
            columnName.StartsWith("has_", StringComparison.OrdinalIgnoreCase) ||
            columnName.StartsWith("allow_", StringComparison.OrdinalIgnoreCase) ||
            columnName.StartsWith("can_", StringComparison.OrdinalIgnoreCase) ||
            columnName.StartsWith("use_", StringComparison.OrdinalIgnoreCase) ||
            columnName.StartsWith("requires_", StringComparison.OrdinalIgnoreCase) ||
            columnName.Equals("price_includes_tax", StringComparison.OrdinalIgnoreCase);
    }

    private static string MapStorageType(string? storageType)
    {
        var value = (storageType ?? string.Empty).Trim().ToLowerInvariant();
        if (value.Contains("bool", StringComparison.Ordinal))
            return RptColType.Boolean.ToString();
        if (value.Contains("timestamp", StringComparison.Ordinal) ||
            value.Contains("datetime", StringComparison.Ordinal))
            return RptColType.DateTime.ToString();
        if (value == "date")
            return RptColType.Date.ToString();
        // Check decimal declarations before integer-like tokens. This keeps
        // NUMERIC(p,s), DECIMAL(p,s), REAL and floating-point columns fractional
        // even when the current stored value has no fractional component.
        if (value.Contains("real", StringComparison.Ordinal) ||
            value.Contains("double", StringComparison.Ordinal) ||
            value.Contains("float", StringComparison.Ordinal) ||
            value.Contains("numeric", StringComparison.Ordinal) ||
            value.Contains("decimal", StringComparison.Ordinal) ||
            value.Contains("money", StringComparison.Ordinal))
            return RptColType.FractionalNumber.ToString();
        if (value.Contains("int", StringComparison.Ordinal) ||
            value is "serial" or "bigserial" or "smallserial" or "smallint" or "integer" or "bigint")
            return RptColType.WholeNumber.ToString();
        return RptColType.Text.ToString();
    }

    private static async Task<List<string>> GetColumnNamesAsync(DbConnection connection, string table, CancellationToken ct)
    {
        var columns = new List<string>();
        if (DatabaseRuntime.IsSqlite())
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"PRAGMA table_info({QuoteIdentifier(table)})";
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                columns.Add(reader.GetString(1));
            return columns;
        }

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT column_name FROM information_schema.columns WHERE table_schema=current_schema() AND table_name=@table ORDER BY ordinal_position";
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@table";
            parameter.Value = table;
            command.Parameters.Add(parameter);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                columns.Add(reader.GetString(0));
        }
        return columns;
    }

    /// <summary>
    /// Columns declared NOT NULL. A blank spreadsheet cell must never be sent
    /// as an explicit NULL to these (it bypasses the column DEFAULT and the
    /// whole import rolls back); the import omits them so the default applies.
    /// </summary>
    private static async Task<HashSet<string>> GetNotNullColumnNamesAsync(DbConnection connection, string table, CancellationToken ct)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var command = connection.CreateCommand();
        if (DatabaseRuntime.IsSqlite())
        {
            command.CommandText = $"PRAGMA table_info({QuoteIdentifier(table)})";
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                if (reader.GetInt32(3) != 0)
                    result.Add(reader.GetString(1));
        }
        else
        {
            command.CommandText = "SELECT column_name FROM information_schema.columns WHERE table_schema=current_schema() AND table_name=@table AND is_nullable='NO'";
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@table";
            parameter.Value = table;
            command.Parameters.Add(parameter);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                result.Add(reader.GetString(0));
        }
        return result;
    }

    private static bool IsItemsTable(string table)
        => table.Equals("items", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// One class card (صنف) as the workbook sees it. The canonical
    /// store is item_groups with kind='class' — the same rows ClsWin
    /// (Class Card), MatCard's class combo and the items directory
    /// tree read, keyed by group_code; items.class_code stores that
    /// CODE. The orphaned item_classes table is read only as a legacy
    /// fallback (Canonical=false) so a class that exists only there
    /// is mirrored into item_groups on import instead of staying
    /// invisible to every directory.
    /// </summary>
    private sealed record ClassCard(
        long Id, string Code, string Name, string NameEn,
        long CardNo, bool Canonical, bool IsDeleted, string LegacyId = "");

    private static async Task<List<ClassCard>> LoadClassCardsAsync(
        DbConnection connection, string companyCode, CancellationToken ct)
    {
        var cards = new List<ClassCard>();
        var tables = await GetTableNamesAsync(connection, ct);
        bool Has(string table) => tables.Any(t =>
            t.Equals(table, StringComparison.OrdinalIgnoreCase));

        if (Has("item_groups"))
        {
            var cols = await GetColumnNamesAsync(connection, "item_groups", ct);
            bool Col(string name) => cols.Contains(name, StringComparer.OrdinalIgnoreCase);
            await using var command = connection.CreateCommand();
            command.CommandText =
                "SELECT group_id, group_code, group_name, " +
                (Col("group_name_en") ? "group_name_en" : "''") + ", " +
                (Col("card_no") ? "card_no" : "0") + ", " +
                (Col("is_deleted") ? "is_deleted" : "0") +
                " FROM item_groups WHERE company_id = @co" +
                (Col("kind") ? " AND kind = 'class'" : string.Empty) +
                " ORDER BY group_code";
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@co";
            parameter.Value = companyCode.Trim();
            command.Parameters.Add(parameter);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                string Text(int i) => reader.IsDBNull(i)
                    ? string.Empty
                    : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture)?.Trim() ?? string.Empty;
                cards.Add(new ClassCard(
                    reader.IsDBNull(0) ? 0 : Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                    Text(1), Text(2), Text(3),
                    reader.IsDBNull(4) ? 0 : Convert.ToInt64(reader.GetValue(4), CultureInfo.InvariantCulture),
                    Canonical: true,
                    IsDeleted: !reader.IsDBNull(5) &&
                        Convert.ToInt64(reader.GetValue(5), CultureInfo.InvariantCulture) != 0));
            }
        }

        if (Has("item_classes"))
        {
            // Legacy orphan store: company_id is the internal Guid.
            var companyId = await FindCompanyIdAsync(connection, companyCode, ct);
            var legacyCols = await GetColumnNamesAsync(connection, "item_classes", ct);
            var nameExpr = legacyCols.Contains("name", StringComparer.OrdinalIgnoreCase)
                ? "name"
                : legacyCols.Contains("class_name_en", StringComparer.OrdinalIgnoreCase)
                    ? "COALESCE(NULLIF(class_name_en, ''), class_name_ar)"
                    : "''";
            await using var command = connection.CreateCommand();
            command.CommandText =
                $"SELECT class_id, class_code, {nameExpr} FROM item_classes " +
                "WHERE (CAST(company_id AS TEXT) = @co OR CAST(company_id AS TEXT) = @code) " +
                (legacyCols.Contains("is_deleted", StringComparer.OrdinalIgnoreCase)
                    ? "AND COALESCE(is_deleted, 0) = 0 "
                    : string.Empty) +
                "ORDER BY class_code";
            foreach (var (name, value) in new[]
                     {
                         ("@co", companyId?.ToString() ?? string.Empty),
                         ("@code", companyCode.Trim())
                     })
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = name;
                parameter.Value = value;
                command.Parameters.Add(parameter);
            }
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                string Text(int i) => reader.IsDBNull(i)
                    ? string.Empty
                    : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture)?.Trim() ?? string.Empty;
                var code = Text(1);
                if (code.Length == 0 || cards.Any(c => c.Canonical &&
                        string.Equals(c.Code, code, StringComparison.OrdinalIgnoreCase)))
                    continue;
                cards.Add(new ClassCard(0, code, Text(2), string.Empty, 0,
                    Canonical: false, IsDeleted: false, LegacyId: Text(0)));
            }
        }
        return cards;
    }

    private static string ClassDisplayName(ClassCard card)
        => !string.IsNullOrWhiteSpace(card.NameEn) ? card.NameEn.Trim()
            : !string.IsNullOrWhiteSpace(card.Name) ? card.Name.Trim()
            : card.Code;

    /// <summary>Export: stored class code (or legacy class id) ->
    /// class NAME for the Class column. When two classes share one
    /// name the code travels instead, so re-import stays unambiguous;
    /// an unknown value travels unchanged.</summary>
    private static string? ClassCodeToName(string? value, IReadOnlyList<ClassCard> cards)
    {
        if (string.IsNullOrWhiteSpace(value)) return value;
        var key = value.Trim();
        var alive = cards.Where(c => !c.IsDeleted).ToList();
        var card = alive.FirstOrDefault(c =>
            string.Equals(c.Code, key, StringComparison.OrdinalIgnoreCase) ||
            (c.LegacyId.Length > 0 &&
             string.Equals(c.LegacyId, key, StringComparison.OrdinalIgnoreCase)));
        if (card == null) return value;
        var name = ClassDisplayName(card);
        if (string.Equals(name, card.Code, StringComparison.OrdinalIgnoreCase))
            return card.Code;
        var sameName = alive.Count(c =>
            string.Equals(ClassDisplayName(c), name, StringComparison.OrdinalIgnoreCase));
        return sameName == 1 ? name : card.Code;
    }

    /// <summary>
    /// Import: resolve one class_code / Class cell to a real class
    /// card and return the CODE items.class_code stores.
    /// A numeric value (1/2/3) finds or creates the class with that
    /// code; a code-like value (CAT-01) likewise; a name value
    /// (laptop) finds the class by name or creates it under the next
    /// free numeric code; "1 - laptop" carries both. Creation runs
    /// in the import transaction, so a rolled-back import leaves no
    /// orphan classes and a committed one always has the folders the
    /// directories group by.
    /// </summary>
    private static async Task<string> EnsureImportedClassAsync(
        DbConnection connection,
        DbTransaction transaction,
        string companyCode,
        object classCell,
        List<ClassCard> cards,
        Dictionary<string, string> cache,
        List<string> groupColumns,
        bool hasSequence,
        CancellationToken ct)
    {
        var text = (classCell switch
        {
            decimal d => d == decimal.Truncate(d)
                ? decimal.Truncate(d).ToString(CultureInfo.InvariantCulture)
                : d.ToString(CultureInfo.InvariantCulture),
            double db => db == Math.Truncate(db)
                ? Math.Truncate(db).ToString(CultureInfo.InvariantCulture)
                : db.ToString(CultureInfo.InvariantCulture),
            _ => Convert.ToString(classCell, CultureInfo.InvariantCulture) ?? string.Empty
        }).Trim();
        if (cache.TryGetValue(text, out var cached))
            return cached;
        if (groupColumns.Count == 0)
            throw new InvalidOperationException(
                "The item_groups class table is missing. Apply the pending database migrations, then import again.");

        string? pairedName = null;
        var pair = Regex.Match(text, @"^(\S+)\s+-\s+(.+)$");
        if (pair.Success && (Regex.IsMatch(pair.Groups[1].Value, @"^[0-9]+$") ||
                cards.Any(c => c.Canonical && !c.IsDeleted && string.Equals(
                    c.Code, pair.Groups[1].Value, StringComparison.OrdinalIgnoreCase))))
        {
            pairedName = pair.Groups[2].Value.Trim();
            text = pair.Groups[1].Value.Trim();
        }

        var alive = cards.Where(c => c.Canonical && !c.IsDeleted).ToList();
        var byCode = alive.FirstOrDefault(c =>
            string.Equals(c.Code, text, StringComparison.OrdinalIgnoreCase));
        if (byCode != null)
            return cache[text] = byCode.Code;

        var byName = alive.Where(c =>
                string.Equals(c.Name.Trim(), text, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(c.NameEn.Trim(), text, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (byName.Count == 1)
            return cache[text] = byName[0].Code;
        if (byName.Count > 1)
            throw new InvalidDataException(
                $"Class name '{text}' matches {byName.Count} classes; put the class code in the Class column instead.");

        // A soft-deleted class with this code comes back rather than
        // a duplicate card being minted beside it.
        var deleted = cards.FirstOrDefault(c => c.Canonical && c.IsDeleted &&
            string.Equals(c.Code, text, StringComparison.OrdinalIgnoreCase));
        if (deleted != null)
        {
            await using var revive = connection.CreateCommand();
            revive.Transaction = transaction;
            revive.CommandText =
                "UPDATE item_groups SET is_deleted = 0" +
                (groupColumns.Contains("status", StringComparer.OrdinalIgnoreCase)
                    ? ", status = 'Active'" : string.Empty) +
                " WHERE group_id = @id AND company_id = @co";
            AddParam(revive, "@id", deleted.Id);
            AddParam(revive, "@co", companyCode);
            await revive.ExecuteNonQueryAsync(ct);
            cards[cards.IndexOf(deleted)] = deleted with { IsDeleted = false };
            return cache[text] = deleted.Code;
        }

        // Legacy item_classes-only class: mirror it canonically.
        var legacy = cards.FirstOrDefault(c => !c.Canonical &&
            (string.Equals(c.Code, text, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(c.LegacyId, text, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(c.Name.Trim(), text, StringComparison.OrdinalIgnoreCase)));

        string code;
        string name;
        if (legacy != null)
        {
            code = legacy.Code;
            name = string.IsNullOrWhiteSpace(legacy.Name) ? legacy.Code : legacy.Name.Trim();
        }
        else if (Regex.IsMatch(text, @"^[0-9]+$"))
        {
            code = text;
            name = pairedName ?? text;
        }
        else if (!text.Any(char.IsWhiteSpace) &&
                 text.Any(ch => char.IsDigit(ch) || ch is '-' or '_' or '.' or '/'))
        {
            code = text;
            name = pairedName ?? text;
        }
        else
        {
            // Name value: next free numeric code, ascending after the
            // highest numeric class code / card number in use.
            var next = Math.Max(
                alive.Select(c => long.TryParse(c.Code, NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out var n) ? n : 0).DefaultIfEmpty(0).Max(),
                alive.Select(c => c.CardNo).DefaultIfEmpty(0).Max()) + 1;
            while (alive.Any(c => string.Equals(c.Code,
                       next.ToString(CultureInfo.InvariantCulture),
                       StringComparison.OrdinalIgnoreCase)))
                next++;
            code = next.ToString(CultureInfo.InvariantCulture);
            name = text;
        }

        var cardNo = await NextClassCardNoAsync(
            connection, transaction, companyCode, groupColumns, hasSequence, ct);
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["company_id"] = companyCode,
            ["card_no"] = cardNo,
            ["group_code"] = code,
            ["group_name"] = name,
            ["group_name_en"] = name,
            ["kind"] = "class",
            ["status"] = "Active",
            ["is_deleted"] = 0,
            ["is_sales_class"] = 0,
            ["created_by"] = AppState.CurrentUser?.Username ?? "import",
            ["created_at"] = AppClock.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            ["updated_by"] = AppState.CurrentUser?.Username ?? "import",
            ["updated_at"] = AppClock.UtcNow.ToString("o", CultureInfo.InvariantCulture)
        };
        var insertColumns = groupColumns
            .Where(values.ContainsKey)
            .ToArray();
        await using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText =
                $"INSERT INTO item_groups ({string.Join(", ", insertColumns.Select(QuoteIdentifier))}) " +
                $"VALUES ({string.Join(", ", insertColumns.Select((_, i) => $"@p{i}"))})";
            for (var i = 0; i < insertColumns.Length; i++)
                AddParam(insert, $"@p{i}", values[insertColumns[i]]);
            await insert.ExecuteNonQueryAsync(ct);
        }
        cards.Add(new ClassCard(0, code, name, name, cardNo,
            Canonical: true, IsDeleted: false));
        LogInfo($"Import created class card | code={code} | name={name} | company={companyCode}");
        return cache[text] = code;
    }

    private static void AddParam(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    /// <summary>Next permanent class-card number, reconciled with
    /// item_group_sequences the same way MatRepo.SaveGroup allocates
    /// it (that allocator is private to Inventory.cs).</summary>
    private static async Task<long> NextClassCardNoAsync(
        DbConnection connection,
        DbTransaction transaction,
        string companyCode,
        IReadOnlyList<string> groupColumns,
        bool hasSequence,
        CancellationToken ct)
    {
        if (!groupColumns.Contains("card_no", StringComparer.OrdinalIgnoreCase))
            return 0;
        async Task<long> ScalarAsync(string sql)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            AddParam(command, "@co", companyCode);
            var value = await command.ExecuteScalarAsync(ct);
            return value is null or DBNull
                ? 0
                : Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }
        async Task ExecAsync(string sql)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            AddParam(command, "@co", companyCode);
            await command.ExecuteNonQueryAsync(ct);
        }

        if (!hasSequence)
            return await ScalarAsync(
                "SELECT COALESCE(MAX(card_no), 0) + 1 FROM item_groups WHERE company_id = @co");
        if (DatabaseRuntime.IsPostgreSql())
        {
            await ExecAsync(
                "INSERT INTO item_group_sequences (company_id, last_card_no) " +
                "SELECT @co, COALESCE(MAX(card_no), 0) FROM item_groups WHERE company_id = @co " +
                "ON CONFLICT (company_id) DO UPDATE SET last_card_no = " +
                "GREATEST(item_group_sequences.last_card_no, EXCLUDED.last_card_no)");
            return await ScalarAsync(
                "INSERT INTO item_group_sequences (company_id, last_card_no) VALUES (@co, 1) " +
                "ON CONFLICT (company_id) DO UPDATE SET last_card_no = " +
                "item_group_sequences.last_card_no + 1 RETURNING last_card_no");
        }
        await ExecAsync(
            "INSERT OR IGNORE INTO item_group_sequences (company_id, last_card_no) " +
            "SELECT @co, COALESCE(MAX(card_no), 0) FROM item_groups WHERE company_id = @co");
        await ExecAsync(
            "UPDATE item_group_sequences SET last_card_no = MAX(last_card_no, " +
            "(SELECT COALESCE(MAX(card_no), 0) FROM item_groups WHERE company_id = @co)) " +
            "WHERE company_id = @co");
        await ExecAsync(
            "UPDATE item_group_sequences SET last_card_no = last_card_no + 1 WHERE company_id = @co");
        return await ScalarAsync(
            "SELECT last_card_no FROM item_group_sequences WHERE company_id = @co");
    }

    private static async Task<List<string>> GetPrimaryKeyColumnsAsync(DbConnection connection, string table, CancellationToken ct)
    {
        var keys = new List<string>();
        await using var command = connection.CreateCommand();
        if (DatabaseRuntime.IsSqlite())
        {
            command.CommandText = $"PRAGMA table_info({QuoteIdentifier(table)})";
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                if (reader.GetInt32(5) > 0)
                    keys.Add(reader.GetString(1));
        }
        else
        {
            command.CommandText = """
                SELECT kcu.column_name
                FROM information_schema.table_constraints tc
                JOIN information_schema.key_column_usage kcu
                  ON tc.constraint_name = kcu.constraint_name
                 AND tc.table_schema = kcu.table_schema
                 AND tc.table_name = kcu.table_name
                WHERE tc.constraint_type = 'PRIMARY KEY'
                  AND tc.table_schema = current_schema()
                  AND tc.table_name = @table
                ORDER BY kcu.ordinal_position
                """;
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@table";
            parameter.Value = table;
            command.Parameters.Add(parameter);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                keys.Add(reader.GetString(0));
        }
        return keys;
    }

    private static async Task<int> UpsertExcelRowAsync(
        DbConnection connection,
        DbTransaction transaction,
        string table,
        Dictionary<string, object?> row,
        IReadOnlyList<string> columns,
        IReadOnlyList<string> primaryKeys,
        CancellationToken ct)
    {
        var selected = columns.Where(row.ContainsKey).ToArray();
        selected = selected.Where(column =>
            !primaryKeys.Contains(column, StringComparer.OrdinalIgnoreCase) || row[column] != null).ToArray();
        var nonKeys = selected.Where(column => !primaryKeys.Contains(column, StringComparer.OrdinalIgnoreCase)).ToArray();
        if (selected.Length == 0)
            throw new InvalidDataException("A row contains no importable fields.");

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var placeholders = selected.Select((_, index) => $"@p{index}").ToArray();
        const string prefix = "INSERT";
        var suffix = nonKeys.Length == 0
            ? " ON CONFLICT DO NOTHING"
            : DatabaseRuntime.IsPostgreSql()
                ? " ON CONFLICT DO UPDATE SET " + string.Join(",", nonKeys.Select(column =>
                    $"{QuoteIdentifier(column)}=EXCLUDED.{QuoteIdentifier(column)}"))
                : " ON CONFLICT DO UPDATE SET " + string.Join(",", nonKeys.Select(column =>
                    $"{QuoteIdentifier(column)}=excluded.{QuoteIdentifier(column)}"));
        command.CommandText = $"{prefix} INTO {QuoteIdentifier(table)} ({string.Join(",", selected.Select(QuoteIdentifier))}) VALUES ({string.Join(",", placeholders)}){suffix}";
        for (var i = 0; i < selected.Length; i++)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = placeholders[i];
            parameter.Value = row[selected[i]] ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }
        return await command.ExecuteNonQueryAsync(ct);
    }

    private static DbConnection CreateConnection()
    {
        var connectionString = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("The active database connection is not configured.");

        if (DatabaseRuntime.IsSqlite())
            return new SqliteConnection(connectionString);
        if (DatabaseRuntime.IsPostgreSql())
            return new ShouTech.Infrastructure.GuardedPgConnection(connectionString);
        throw new NotSupportedException("The configured database provider cannot export tabular data.");
    }

    private static async Task<HashSet<string>> GetTableNamesAsync(DbConnection connection, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = DatabaseRuntime.IsSqlite()
            ? "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'"
            : "SELECT table_name FROM information_schema.tables WHERE table_schema=current_schema() AND table_type='BASE TABLE'";
        await using var reader = await command.ExecuteReaderAsync(ct);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (await reader.ReadAsync(ct))
            names.Add(reader.GetString(0));
        return names;
    }

    private static bool IsCompanyCodeScopedTable(string tableName)
    {
        // Step 10: the company-key shape is decided by GuidCompanyTables
        // (the FK-declaring tables store the internal Guid; every other
        // catalog table stores the company CODE). The previous list put
        // chart_of_accounts / brands / item_classes /
        // units_of_measure in the CODE family, so an Accounts import
        // wrote a company code into a Guid-keyed FK column.
        return !GuidCompanyTables.Contains(tableName);
    }

    private static async Task<object?> FindCompanyIdAsync(DbConnection connection, string companyCode, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(companyCode))
            return null;

        var tables = await GetTableNamesAsync(connection, ct);
        var companyTable = tables.FirstOrDefault(x => string.Equals(x, "companies", StringComparison.OrdinalIgnoreCase));

        // Some development/tenant databases are already scoped to one company and
        // intentionally do not carry the global companies registry. In that model,
        // company_id values in tenant tables are the active company code itself.
        if (companyTable == null)
            return companyCode.Trim();

        var companyColumns = await GetColumnNamesAsync(connection, companyTable, ct);
        var idColumn = companyColumns.FirstOrDefault(x => x.Equals("company_id", StringComparison.OrdinalIgnoreCase));
        var codeColumn = companyColumns.FirstOrDefault(x => x.Equals("company_code", StringComparison.OrdinalIgnoreCase));
        if (idColumn == null || codeColumn == null)
            throw new InvalidOperationException(
                $"The '{companyTable}' table exists in the current database but does not contain the required company_id and company_code columns. Check the database schema or apply the pending migrations.");

        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {QuoteIdentifier(idColumn)} FROM {QuoteIdentifier(companyTable)} " +
            $"WHERE TRIM({QuoteIdentifier(codeColumn)}) = @companyCode OR TRIM({QuoteIdentifier(idColumn)}) = @companyCode LIMIT 1";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@companyCode";
        parameter.Value = companyCode.Trim();
        command.Parameters.Add(parameter);
        var value = await command.ExecuteScalarAsync(ct);
        if (value is null or DBNull)
            throw new InvalidOperationException(
                $"Company '{companyCode}' is not registered in the current database. Verify that the selected company and database belong together, or run the company/database initialization step.");
        return value;
    }

    /// <summary>Document kinds a document/line dataset contains (Step 10).</summary>
    private static string[] DocKindsFor(DataExportFilter filter) => filter switch
    {
        DataExportFilter.SalesDocuments or DataExportFilter.SalesLines => ["SAL", "POS"],
        DataExportFilter.SalesReturnDocuments or DataExportFilter.SalesReturnLines => ["SRT"],
        DataExportFilter.PurchaseDocuments or DataExportFilter.PurchaseLines => ["PUR"],
        DataExportFilter.PurchaseReturnDocuments or DataExportFilter.PurchaseReturnLines => ["PRT"],
        _ => []
    };

    /// <summary>Party kind ('C'/'S') a party/group dataset contains, if any.</summary>
    private static string? PartyKindFor(DataExportFilter filter) => filter switch
    {
        DataExportFilter.CustomerParties or DataExportFilter.CustomerGroups => "C",
        DataExportFilter.SupplierParties or DataExportFilter.SupplierGroups => "S",
        _ => null
    };

    /// <summary>
    /// Builds the company-scoped export query for a catalog dataset
    /// (Step 10, DX-01). The predicate matches the company's OWN keys —
    /// its code and its internal Guid — because the schema stores
    /// company_id in both shapes (Steps 4/9); it can therefore never
    /// match another company's rows, whichever shape a table uses.
    /// Line tables without a company_id are scoped through their parent
    /// document. A dataset that cannot be scoped is refused, never
    /// exported unfiltered.
    /// </summary>
    private static async Task<(string Sql, List<(string Name, object Value)> Parameters)> BuildScopedExportQueryAsync(
        DbConnection connection,
        DataExportOption option,
        IReadOnlyList<string> columns,
        string companyCode,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(companyCode))
            throw new InvalidOperationException("The active company could not be determined, so the dataset was not exported.");

        var parameters = new List<(string Name, object Value)>();
        var keyValues = new List<string>();
        void AddKey(string? value)
        {
            if (!string.IsNullOrWhiteSpace(value) && !keyValues.Contains(value.Trim(), StringComparer.OrdinalIgnoreCase))
                keyValues.Add(value.Trim());
        }
        AddKey(companyCode);
        var internalId = await FindCompanyIdAsync(connection, companyCode, ct);
        AddKey(internalId?.ToString());
        if (keyValues.Count == 0)
            throw new InvalidOperationException("The active company could not be matched to the current database, so the dataset was not exported.");

        string CompanyPredicate(string alias)
        {
            var parts = new List<string>();
            for (var i = 0; i < keyValues.Count; i++)
            {
                var name = $"@scope{i}";
                parameters.Add((name, keyValues[i]));
                parts.Add($"CAST({alias}{QuoteIdentifier("company_id")} AS TEXT) = {name}");
            }
            return "(" + string.Join(" OR ", parts) + ")";
        }

        string ExtraPredicates(string alias, IReadOnlyList<string> scopeColumns)
        {
            var extra = string.Empty;
            var kinds = DocKindsFor(option.Filter);
            if (kinds.Length > 0 && scopeColumns.Contains("doc_kind", StringComparer.OrdinalIgnoreCase))
            {
                var names = new List<string>();
                for (var i = 0; i < kinds.Length; i++)
                {
                    var name = $"@kind{i}";
                    parameters.Add((name, kinds[i]));
                    names.Add(name);
                }
                extra += $" AND {alias}{QuoteIdentifier("doc_kind")} IN ({string.Join(", ", names)})";
            }
            var partyKind = PartyKindFor(option.Filter);
            if (partyKind != null && scopeColumns.Contains("kind", StringComparer.OrdinalIgnoreCase))
            {
                parameters.Add(("@partyKind", partyKind));
                extra += $" AND {alias}{QuoteIdentifier("kind")} = @partyKind";
            }
            return extra;
        }

        var table = QuoteIdentifier(option.TableName);
        if (ParentScopeByTable.TryGetValue(option.TableName, out var parent))
        {
            var parentColumns = await GetColumnNamesAsync(connection, parent.ParentTable, ct);
            if (!parentColumns.Contains("company_id", StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException($"The dataset '{option.Key}' cannot be safely restricted to the active company, so it was not exported.");
            var sql =
                $"SELECT l.* FROM {table} l JOIN {QuoteIdentifier(parent.ParentTable)} p " +
                $"ON p.{QuoteIdentifier(parent.ParentKey)} = l.{QuoteIdentifier(parent.ChildKey)} " +
                $"WHERE {CompanyPredicate("p.")}{ExtraPredicates("p.", parentColumns)}";
            return (sql, parameters);
        }

        if (option.TableName.Equals("companies", StringComparison.OrdinalIgnoreCase))
        {
            parameters.Add(("@scopeCode", companyCode.Trim()));
            var byId = CompanyPredicate(string.Empty);
            return ($"SELECT * FROM {table} WHERE {QuoteIdentifier("company_code")} = @scopeCode OR {byId}", parameters);
        }

        if (!columns.Contains("company_id", StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException($"The dataset '{option.Key}' cannot be safely restricted to the active company, so it was not exported.");

        return ($"SELECT * FROM {table} WHERE {CompanyPredicate(string.Empty)}{ExtraPredicates(string.Empty, columns)}", parameters);
    }

    private static bool IsCompanyIndependent(string tableName)
        // Step 10: after the catalog repair, NO catalog dataset is
        // company-independent. currencies and units_of_measure carry a
        // NOT NULL company_id (031 / 001) and are company-scoped like
        // everything else; account_types / tax_codes no longer exist.
        // The companies dataset is handled by its own branch in
        // ImportRowsAsync (its company_id is its own primary key).
        => tableName.Equals("companies", StringComparison.OrdinalIgnoreCase);

    // Phase 4: identifier quoting is centralized in SqlIdentifier, which rejects
    // any identifier outside [A-Za-z_][A-Za-z0-9_]* instead of merely escaping it.
    // All callers pass catalog- or schema-derived names (export catalog seeds,
    // PRAGMA / information_schema column reads), never raw user input.
    private static string QuoteIdentifier(string value)
        => SqlIdentifier.Quote(value);

    private static RptColType GetColumnType(string columnName, Type valueType)
    {
        var name = columnName.ToLowerInvariant();
        if (valueType == typeof(bool) || name.StartsWith("is_", StringComparison.Ordinal) || name.StartsWith("allow_", StringComparison.Ordinal))
            return RptColType.Boolean;
        if (valueType == typeof(DateTime) || name.EndsWith("_at", StringComparison.Ordinal) || name.EndsWith("_date", StringComparison.Ordinal))
            return name.EndsWith("_at", StringComparison.Ordinal) ? RptColType.DateTime : RptColType.Date;
        if (valueType == typeof(byte) || valueType == typeof(short) || valueType == typeof(int) || valueType == typeof(long))
            return RptColType.WholeNumber;
        if (valueType == typeof(decimal) || valueType == typeof(double) || valueType == typeof(float))
            return name.Contains("amount", StringComparison.Ordinal) || name.Contains("price", StringComparison.Ordinal) || name.Contains("cost", StringComparison.Ordinal) || name.Contains("balance", StringComparison.Ordinal) || name.Contains("total", StringComparison.Ordinal)
                ? RptColType.Money
                : RptColType.FractionalNumber;
        return RptColType.Text;
    }

    /// <summary>Owner 2026-12-18 desired export format: human-
    /// readable English Title-Case headers like his sample file
    /// (Cls Id, Item No, Name, Items Group Code, Item Type, Class,
    /// Brand, ..., Unit1, Unit1 Factor, Unit1 Barcode), with the
    /// naming corrections Category -> Class and Itm Grp -> Items
    /// Group. Import maps by header name and accepts these labels,
    /// the snake_case field names, and the retired labels.</summary>
    internal static string ExportHeaderLabel(string field)
        => field.ToLowerInvariant() switch
        {
            "item_id" => "Cls Id",
            "code" => "Item No",
            "group_code" => "Items Group Code",
            "class_code" => "Class",
            _ => Humanize(field)
        };

    private static string Humanize(string value)
    {
        var words = Regex.Replace(value, "([a-z0-9])([A-Z])", "$1 $2").Replace('_', ' ');
        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(words.ToLowerInvariant());
    }

    private static string ToSnakeCase(string value)
        => Regex.Replace(value, "([a-z0-9])([A-Z])", "$1_$2").Replace('-', '_').ToLowerInvariant();
}
