#nullable enable

using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.App.Reporting.Invoices;
using ShouTech.Domain;

namespace ShouTech.App.Services;

/// <summary>
/// Builds warning facts for the entry windows from live data and
/// evaluates them through the pure WarnEval core (Options ->
/// Warnings). The windows show the hits through BaseWin's confirm
/// helper; this service never shows UI. Depth lives in OptWin —
/// entry windows stay simple (Man's design principle).
/// </summary>
public static class WarnGate
{
    public static WarnSettings Settings => UsrPrefLoad().ToWarnSettings();

    private static Configuration.UsrPref UsrPrefLoad() => Configuration.UsrPref.Load();

    /// <summary>Invoice warnings: date, duplicate materials and
    /// stock levels for stock-out kinds. Stock facts use base
    /// units (qty × unit equivalent, the StkPost rule) and the
    /// material_stock_balances available quantity.</summary>
    public static IReadOnlyList<WarnHit> InvoiceWarnings(InvDoc doc)
    {
        var s = Settings;
        var hits = new List<WarnHit>();
        hits.AddRange(WarnEval.DateWarnings(s,
            DateOnly.FromDateTime(doc.DocDate), DateOnly.FromDateTime(DateTime.Today)));
        hits.AddRange(WarnEval.DuplicateMaterialWarnings(s,
            doc.Lines.Select(l => l.MaterialCode)));
        if (IsStockOut(doc.Kind) || IsStockIn(doc.Kind))
            hits.AddRange(WarnEval.StockWarnings(s, StockFacts(doc)));
        return hits;
    }

    /// <summary>Hard per-line requirements from the company file
    /// options (warehouse/expiry/category/cost-center). Non-empty
    /// means posting must stop until the lines are completed.</summary>
    public static IReadOnlyList<WarnHit> InvoiceRequirements(InvDoc doc)
    {
        var options = CoOptSvc.Load();
        if (!options.RequireWarehousePerLine && !options.RequireExpiryPerLine &&
            !options.RequireCategoryPerLine && !options.RequireCostCenterPerLine)
            return Array.Empty<WarnHit>();
        var facts = new List<LineRequireEval.LineFacts>();
        foreach (var line in doc.Lines)
        {
            var mat = MaterialFacts(line.MaterialId, line.MaterialCode);
            var warehouse = line.WarehouseId ?? doc.WarehouseId;
            DateOnly? expiry = line.BatchAllocations
                .Select(b => DateOnly.TryParse(b.ExpiryDate, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var d) ? d : (DateOnly?)null)
                .FirstOrDefault(d => d is not null);
            facts.Add(new LineRequireEval.LineFacts(
                line.MaterialCode,
                warehouse is > 0 ? warehouse.Value.ToString(CultureInfo.InvariantCulture) : null,
                expiry,
                mat?.Category,
                string.IsNullOrWhiteSpace(doc.CostCenter) ? null : doc.CostCenter,
                mat?.IsStocked ?? false,
                mat?.HasExpiry ?? false));
        }
        return LineRequireEval.Evaluate(options, facts);
    }

    public static IReadOnlyList<WarnHit> JournalWarnings(
        IEnumerable<JournalLineFact> lines, DateOnly docDate)
    {
        var s = Settings;
        var hits = new List<WarnHit>();
        hits.AddRange(WarnEval.DateWarnings(s, docDate, DateOnly.FromDateTime(DateTime.Today)));
        hits.AddRange(WarnEval.JournalWarnings(s, lines));
        return hits;
    }

    public static IReadOnlyList<WarnHit> PaymentWarnings(decimal payment, decimal openDebt) =>
        WarnEval.PaymentWarnings(Settings, payment, openDebt);

    /// <summary>Unit equivalent vs the material's first unit (the
    /// StkPost rule), for unit-change price behavior.</summary>
    public static decimal UnitEquivalent(long materialId, string? unit)
    {
        try
        {
            using var connection = OpenConnection();
            using var tx = connection.BeginTransaction();
            var (baseQty, _) = StkPost.ToBaseUnits(connection, tx, materialId, unit, 1m, 0m);
            tx.Rollback();
            return baseQty <= 0 ? 1m : baseQty;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "WarnGate.UnitEquivalent");
            return 1m;
        }
    }

    /// <summary>Purchase default price under the governed price
    /// basis (Options -> Defaults): Max / Middle (average cost) /
    /// LastPurchase, falling back to the card price.</summary>
    public static decimal PurchaseDefaultPrice(long? materialId, decimal cardPrice)
    {
        if (materialId is not > 0) return cardPrice;
        try
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            var maxFn = DatabaseRuntime.IsPostgreSql() ? "GREATEST" : "MAX";
            command.CommandText = $"""
                SELECT avg_cost, last_purchase_cost,
                       {maxFn}(price_retail, price_wholesale, price_special, price_list,
                           price_export, price_distributor, price_online)
                FROM materials WHERE company_id=@company AND material_id=@id AND is_deleted=0;
                """;
            Add(command, "@company", AppState.CurrentCompanyCode);
            Add(command, "@id", materialId.Value);
            using var reader = command.ExecuteReader();
            if (!reader.Read()) return cardPrice;
            return PriceBasisEval.Resolve(
                Configuration.UsrPref.Load().PriceBasisValue,
                cardPrice, Dec(reader.GetValue(0)), Dec(reader.GetValue(1)), Dec(reader.GetValue(2)));
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "WarnGate.PurchaseDefaultPrice");
            return cardPrice;
        }
    }

    /// <summary>Stored equivalence rate for a currency on a date
    /// (currency_rates), or null when none is recorded.</summary>
    public static decimal? CurrencyRate(string currencyCode, DateOnly date)
    {
        try
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT rate FROM currency_rates
                WHERE company_id=@company AND currency_code=@code
                  AND rate_date<=@date AND is_deleted=0
                ORDER BY rate_date DESC LIMIT 1;
                """;
            Add(command, "@company", AppState.CurrentCompanyCode);
            Add(command, "@code", currencyCode ?? string.Empty);
            Add(command, "@date", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            var value = command.ExecuteScalar();
            return value is null or DBNull ? null : Convert.ToDecimal(value, CultureInfo.InvariantCulture);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "WarnGate.CurrencyRate");
            return null;
        }
    }

    private static bool IsStockOut(InvDocKind kind) => kind is
        InvDocKind.SalesInvoice or InvDocKind.PosSale or InvDocKind.StockOut
        or InvDocKind.PurchaseReturn;

    // Stock-in kinds carry a signed (negative) QtyOut so the
    // above-maximum warning can fire on purchase/stock-in, as in
    // Al-Ameen; below-level warnings stay stock-out only (WarnEval).
    private static bool IsStockIn(InvDocKind kind) => kind is
        InvDocKind.PurchaseInvoice or InvDocKind.SalesReturn
        or InvDocKind.StockIn or InvDocKind.OpeningStock;

    private sealed record MatFacts(
        bool IsStocked, bool HasExpiry, string? Category,
        decimal MinQty, decimal MaxQty, decimal ReorderQty, decimal SafetyStock,
        decimal QtyOnHand);

    private static MatFacts? MaterialFacts(long? materialId, string code)
    {
        try
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            // On-hand comes from the live stock balances, never
            // materials.qty_on_hand: the valuation engine maintains
            // balances, not that denormalized card column, so warning
            // facts read from it were stale (often zero).
            var notDeleted = DatabaseRuntime.IsPostgreSql() ? "is_deleted=FALSE" : "is_deleted=0";
            command.CommandText = $"""
                SELECT m.is_stocked, m.is_service, m.has_expiry, m.category,
                       m.min_qty, m.max_qty, m.reorder_qty, m.safety_stock,
                       COALESCE((SELECT SUM(b.available_qty)
                                 FROM material_stock_balances b
                                 WHERE b.company_id=m.company_id
                                   AND b.material_id=m.material_id
                                   AND b.{notDeleted}), 0)
                FROM materials m
                WHERE m.company_id=@company AND m.{notDeleted}
                  AND (@id IS NOT NULL AND m.material_id=@id OR @id IS NULL AND m.code=@code)
                LIMIT 1;
                """;
            Add(command, "@company", AppState.CurrentCompanyCode);
            Add(command, "@id", materialId);
            Add(command, "@code", code ?? string.Empty);
            using var reader = command.ExecuteReader();
            if (!reader.Read()) return null;
            var stocked = Truthy(reader.GetValue(0)) && !Truthy(reader.GetValue(1));
            return new MatFacts(
                stocked,
                Truthy(reader.GetValue(2)),
                Str(reader.GetValue(3)),
                Dec(reader.GetValue(4)), Dec(reader.GetValue(5)),
                Dec(reader.GetValue(6)), Dec(reader.GetValue(7)),
                Dec(reader.GetValue(8)));
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "WarnGate.MaterialFacts");
            return null;
        }
    }

    private static List<StockLineFact> StockFacts(InvDoc doc)
    {
        var stockIn = IsStockIn(doc.Kind);
        var facts = new List<StockLineFact>();
        try
        {
            using var connection = OpenConnection();
            using var tx = connection.BeginTransaction();
            foreach (var line in doc.Lines)
            {
                var mat = MaterialFacts(line.MaterialId, line.MaterialCode);
                if (mat is null || !mat.IsStocked) continue;
                var materialId = line.MaterialId ?? ResolveMaterialId(connection, tx, line.MaterialCode);
                if (materialId is null) continue;
                var (baseQty, _) = StkPost.ToBaseUnits(
                    connection, tx, materialId.Value, line.Unit, line.Qty, line.UnitPrice);
                var warehouseId = line.WarehouseId ?? doc.WarehouseId;
                var warehouseOnHand = warehouseId is > 0
                    ? WarehouseAvailable(connection, tx, warehouseId.Value, materialId.Value)
                    : mat.QtyOnHand;
                facts.Add(new StockLineFact(
                    line.MaterialCode, stockIn ? -baseQty : baseQty,
                    mat.QtyOnHand, warehouseOnHand,
                    mat.MinQty, mat.MaxQty, mat.ReorderQty, true,
                    mat.SafetyStock, stockIn));
            }
            tx.Rollback();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "WarnGate.StockFacts");
        }
        return facts;
    }

    private static long? ResolveMaterialId(DbConnection connection, DbTransaction tx, string code)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText =
            "SELECT material_id FROM materials WHERE company_id=@company AND code=@code AND is_deleted=0 LIMIT 1;";
        Add(command, "@company", AppState.CurrentCompanyCode);
        Add(command, "@code", code ?? string.Empty);
        var value = command.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private static decimal WarehouseAvailable(
        DbConnection connection, DbTransaction tx, long warehouseId, long materialId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = DatabaseRuntime.IsPostgreSql()
            ? "SELECT available_qty FROM material_stock_balances WHERE company_id=@c AND warehouse_id=@w AND material_id=@m AND is_deleted=FALSE LIMIT 1;"
            : "SELECT available_qty FROM material_stock_balances WHERE company_id=@c AND warehouse_id=@w AND material_id=@m AND is_deleted=0 LIMIT 1;";
        Add(command, "@c", AppState.CurrentCompanyCode);
        Add(command, "@w", warehouseId);
        Add(command, "@m", materialId);
        var value = command.ExecuteScalar();
        return value is null or DBNull ? 0m : Convert.ToDecimal(value, CultureInfo.InvariantCulture);
    }

    private static DbConnection OpenConnection()
    {
        var connectionString = DatabaseRuntime.GetConnectionString();
        DbConnection connection = DatabaseRuntime.IsPostgreSql()
            ? new NpgsqlConnection(connectionString)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(connectionString ?? string.Empty));
        connection.Open();
        return connection;
    }

    private static void Add(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    private static bool Truthy(object? value) => value switch
    {
        null or DBNull => false,
        bool b => b,
        _ => Convert.ToInt64(value, CultureInfo.InvariantCulture) != 0
    };

    private static decimal Dec(object? value) =>
        value is null or DBNull ? 0m : Convert.ToDecimal(value, CultureInfo.InvariantCulture);

    private static string? Str(object? value) =>
        value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
}
