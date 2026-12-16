// ========================================================================
// FILE: Services/DataExchangeGuard.cs
// PROJECT: SHOUTECH ERP — Data-exchange import governance (Fix Phase Step 10)
//
// One service-layer gate for EVERY import path of the data-exchange
// surface (STEI full package, STEI dataset package, Excel workbook,
// .shx container):
//
//   * Permission: an import runs only when the signed-in session holds
//     DATA.IMPORT (PermCat.Data.Import). Before Step 10 the code existed
//     in the permission catalog but was referenced by no code, so any
//     authenticated user who could open DatWin could import — and
//     overwrite — data (sweep DX-03). The check lives HERE, in the
//     service layer, so no caller (window, backup service, future API)
//     can bypass it by opening a different surface. Backup RESTORE does
//     not pass through this gate: it is governed by BACKUP.RESTORE in
//     BkpServ, which calls the engine's restore entry point instead.
//
//   * Denial: a refused import throws a catalog-coded AppError
//     (DATA-4004), is reported through AppHost.Errors, and is written to
//     the durable security audit log as DATA_IMPORT_DENIED.
//
//   * Audit: every completed import (success or partial/rolled-back) is
//     written to the security audit log as DATA_IMPORT with the package
//     or dataset identity and the honest row counts (sweep DX-06:
//     previously no import of any kind left an audit row).
//
//   * Legacy tables: packages produced before migrations 059/061/063
//     can carry tables the current schema dropped (accounts, customers,
//     suppliers, bank_accounts). Those tables must never be recreated
//     by an import; the STEI engine skips them and names them in the
//     import audit details (Step 2 flag F-3).
//
//   * Posting ownership: a single-table (.stei dataset) import inserts
//     rows directly, so it can never carry a document together with its
//     lines, journal entry and stock movements. Landing one of those
//     tables alone would create headers without lines, journals without
//     documents, movements without balances — facts the posting engines
//     never validated or effected. Single-table import is therefore an
//     ALLOWLIST of master-data tables (DATA-4007 for everything else,
//     including tables added later); transactional and balance data
//     travel only in a full company package / restore, where every
//     companion table arrives in the same transaction, or are posted
//     through the application. Engine-owned balance columns on the
//     allowed master tables are stripped, never written.
// ========================================================================

#nullable enable

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ShouTech.Domain;

namespace ShouTech.App.Services;

/// <summary>Import governance shared by all data-exchange import paths.</summary>
public static class DataExchangeGuard
{
    /// <summary>
    /// Tables dropped by the unification migrations (059 accounts,
    /// 061 customers/suppliers, 063 bank_accounts — dead since Step 8 and
    /// removed from every writer/catalog). A pre-unification package may
    /// still carry them; import skips them instead of recreating orphan
    /// legacy tables or failing the whole package.
    /// </summary>
    public static readonly IReadOnlySet<string> LegacyDroppedTables =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "accounts",
            "customers",
            "suppliers",
            "bank_accounts"
        };

    public static bool IsLegacyDroppedTable(string tableName)
        => !string.IsNullOrWhiteSpace(tableName) && LegacyDroppedTables.Contains(tableName.Trim());

    /// <summary>
    /// The ONLY tables a single-table dataset import may land: master
    /// data with no posting effects of its own. This mirrors the Master
    /// datasets in the DataExportSvc catalog; keep the two in step (a
    /// catalog test pins them together). An allowlist, not a denylist,
    /// so a future posting/balance table is refused by default instead
    /// of silently becoming importable.
    /// </summary>
    public static readonly IReadOnlySet<string> SingleTableImportTables =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "chart_of_accounts", "materials", "product_categories", "brands",
            "material_attributes", "material_suppliers", "material_extra_barcodes",
            "parties", "party_groups", "sales_reps", "sales_rep_targets",
            "warehouses", "units_of_measure", "fiscal_years", "currencies",
            "currency_rates", "banks", "pos_terminals"
        };

    public static bool IsSingleTableImportAllowed(string? tableName)
        => !string.IsNullOrWhiteSpace(tableName)
           && SingleTableImportTables.Contains(tableName.Trim());

    /// <summary>
    /// Live balance / engine-owned columns on otherwise importable
    /// master tables. Every single-table import path (Excel, .shx and
    /// .stei dataset alike) strips these and reports them instead of
    /// writing them: a material's on-hand quantity and average cost, a
    /// sales rep's actuals, and a party's opening-balance marker (which
    /// is only meaningful together with its opening journal entry)
    /// change only through posting. Full-package import / restore does
    /// NOT strip them — there the companion journal/stock tables land
    /// in the same transaction, so the values are already-posted facts.
    /// chart_of_accounts needs no entry: its cached balance columns
    /// were dropped (migration 059); balances are computed from posted
    /// journal lines.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string[]> EngineOwnedColumnsByTable =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["materials"] = ["qty_on_hand", "avg_cost"],
            ["sales_rep_targets"] = ["actual_sales", "commission_earned"],
            ["parties"] = ["opening_balance_amount", "opening_balance_date", "opening_journal_id"]
        };

    /// <summary>
    /// The posting-ownership gate for single-table dataset packages.
    /// Throws <see cref="AppError"/> DATA-4007 — reported and
    /// audit-logged as DATA_IMPORT_DENIED — when the table is not
    /// master data. Runs before the package is opened, so a refused
    /// import reads nothing and writes nothing.
    /// </summary>
    public static void RequireSingleTableImportAllowed(string datasetKey, string? tableName, string operation = "STEI dataset package")
    {
        if (IsSingleTableImportAllowed(tableName))
            return;

        var user = CurrentUserName();
        var company = AppState.CurrentCompanyCode ?? string.Empty;
        AppHost.Errors.Report(
            ErrorCodes.PostingOwnedDatasetImportNotAllowed, null,
            $"DataExchangeGuard.RequireSingleTableImportAllowed | dataset={datasetKey} | table={tableName} | user={user}");
        _ = SecurityAuditLog.WriteAsync(
            company, AppState.CurrentUser?.Id, user,
            SecurityAuditLog.DataImportDenied,
            $"operation={operation} '{datasetKey}' | table={tableName} | single-table package of posting-owned data refused (DATA-4007)");
        throw new AppError(
            ErrorCodes.PostingOwnedDatasetImportNotAllowed,
            "Transactional and balance data cannot be imported as a single-table .stei dataset package, because that would bypass the posting engines. Import a full company .stei package, or post the documents in ShouTech. Single-table dataset packages are for master data only.");
    }

    /// <summary>
    /// The DATA.IMPORT gate. Throws <see cref="AppError"/> DATA-4004 when
    /// the current session lacks the permission; the denial is reported
    /// and audit-logged before the throw, and nothing has been written
    /// to the database at that point.
    /// </summary>
    /// <param name="operation">Short path identifier for the audit details (e.g. "STEI full package").</param>
    public static void RequireImportPermission(string operation)
    {
        if (AppHost.Permissions.Has(PermCat.Data.Import))
            return;

        var user = CurrentUserName();
        var company = AppState.CurrentCompanyCode ?? string.Empty;
        AppHost.Errors.Report(
            ErrorCodes.ImportPermissionDenied, null,
            $"DataExchangeGuard.RequireImportPermission | operation={operation} | user={user}");
        _ = SecurityAuditLog.WriteAsync(
            company, AppState.CurrentUser?.Id, user,
            SecurityAuditLog.DataImportDenied,
            $"operation={operation} | user lacks DATA.IMPORT");
        throw new AppError(
            ErrorCodes.ImportPermissionDenied,
            "You do not have permission to import data (DATA.IMPORT).");
    }

    /// <summary>
    /// Durable audit row for a completed import attempt. Best-effort by
    /// design (SecurityAuditLog never throws into the caller), awaited so
    /// the row is durable before the caller reports success.
    /// </summary>
    public static async Task WriteImportAuditAsync(string details)
    {
        await SecurityAuditLog.WriteAsync(
            AppState.CurrentCompanyCode ?? string.Empty,
            AppState.CurrentUser?.Id,
            CurrentUserName(),
            SecurityAuditLog.DataImport,
            details);
    }

    internal static string CurrentUserName()
    {
        var user = AppState.CurrentUser;
        if (user is not null)
            return !string.IsNullOrWhiteSpace(user.Username) ? user.Username : user.FullName;
        return Environment.UserName;
    }
}
