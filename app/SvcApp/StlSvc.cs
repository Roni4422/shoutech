using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Views;
using ShouTech.Domain;

namespace ShouTech.App.Services;

/// <summary>
/// Inventory settlement — تسوية جردية (owner definition 2026-12-18).
///
/// Comparison columns: جرد البرنامج (program/book count), الجرد
/// الفعلي (actual count), الفرق (difference = program − actual).
///   difference &gt; 0  program qty GREATER than actual
///                      → stock EXIT invoice (فاتورة إخراج مواد)
///                        for the difference, matching program to actual.
///   difference &lt; 0  program qty LESS than actual
///                      → stock ENTRY invoice (فاتورة إدخال مواد)
///                        for the difference.
///   difference = 0     → no invoice line.
/// Pressing Save issues BOTH invoices (each only when its
/// differences exist) together with the settlement record and its
/// audit events in ONE transaction — any failure rolls back all.
/// Stock entry/exit invoices are inventory-only: NO journal voucher
/// (standing owner rule). A saved settlement is never edited or
/// deleted silently; Reverse creates a compensating settlement
/// (entry/exit swapped) linked to the original.
///
/// Quantities are expressed in the counting unit chosen in the count
/// window; UnitFactor is that unit's equivalent against the first
/// (base) unit (unlimited units). The generated invoice lines carry
/// the counting unit and quantity, and StkPost converts
/// qty × equivalent into base-unit stock. UnitCostBase is internal
/// valuation only — price is not a settlement-table field and is
/// never shown there. Service / non-stock materials never appear in
/// settlement stock lines (rejected here, excluded by the count
/// window's LoadStockRows).
/// </summary>
public static class StlSvc
{
    public sealed record Line(
        long MaterialId,
        string MaterialCode,
        string MaterialName,
        string Unit,
        decimal UnitFactor,
        decimal ProgramQty,
        decimal ActualQty,
        decimal UnitCostBase)
    {
        /// <summary>الفرق = program − actual. Positive = shortage
        /// against the program (exit), negative = surplus (entry).</summary>
        public decimal Difference => ProgramQty - ActualQty;
    }

    public sealed record Request(
        long WarehouseId,
        string WarehouseName,
        DateTime SettleDate,
        DateTime? DateFrom,
        DateTime? DateTo,
        string CostCenter,
        string Reason,
        IReadOnlyList<Line> Lines);

    public sealed record Result(
        string SettlementId,
        string SettlementNo,
        long? EntryDocId,
        string EntryDocNo,
        long? ExitDocId,
        string ExitDocNo,
        int EntryLines,
        int ExitLines);

    public sealed record Header(
        string SettlementId,
        string SettlementNo,
        long WarehouseId,
        string WarehouseName,
        DateTime SettleDate,
        DateTime? DateFrom,
        DateTime? DateTo,
        string CostCenter,
        string Reason,
        string Status,
        long? EntryDocId,
        string EntryDocNo,
        long? ExitDocId,
        string ExitDocNo,
        string? ReversalOfId,
        string? ReversedById,
        string CreatedBy);

    public sealed record StoredLine(
        long MaterialId,
        string MaterialCode,
        string MaterialName,
        string Unit,
        decimal UnitFactor,
        decimal ProgramQty,
        decimal ActualQty,
        decimal DifferenceQty,
        string DocKind,
        long? DocId);

    /// <summary>Pure split of counted lines into the entry-invoice
    /// lines (negative difference) and exit-invoice lines (positive
    /// difference). Zero differences go to neither invoice.</summary>
    public static (IReadOnlyList<Line> Entry, IReadOnlyList<Line> Exit) Plan(
        IEnumerable<Line> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var entry = new List<Line>();
        var exit = new List<Line>();
        foreach (var line in lines)
        {
            if (line.Difference > 0m) exit.Add(line);
            else if (line.Difference < 0m) entry.Add(line);
        }
        return (entry, exit);
    }

    private static string Company => AppState.CurrentCompanyCode?.Trim() ?? string.Empty;
    private static bool IsPg => DatabaseRuntime.IsPostgreSql();

    private static void RequirePermission(Func<string, bool>? hasPermission)
    {
        // A null predicate is the trusted internal/test path only;
        // every window path passes the session predicate so the
        // service layer, not only the button, enforces the key.
        if (hasPermission is not null && !hasPermission(PermCat.Inventory.StockSettle))
            throw new AppError(ErrorCodes.PermissionDenied,
                $"Inventory settlement requires the permission '{PermCat.Inventory.StockSettle}'.",
                PermCat.Inventory.StockSettle);
    }

    private static void Validate(Request request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.WarehouseId);
        if (string.IsNullOrWhiteSpace(request.Reason))
            throw new ArgumentException("A settlement reason is required.", nameof(request));
        if (request.Lines.Count == 0)
            throw new ArgumentException("There are no counted lines to settle.", nameof(request));
        var seen = new HashSet<long>();
        foreach (var line in request.Lines)
        {
            if (line.MaterialId <= 0 || string.IsNullOrWhiteSpace(line.MaterialCode))
                throw new ArgumentException("Every settlement line must identify a material.", nameof(request));
            if (!seen.Add(line.MaterialId))
                throw new ArgumentException(
                    $"Material '{line.MaterialCode}' appears more than once.", nameof(request));
            if (line.ActualQty < 0m)
                throw new ArgumentOutOfRangeException(nameof(request),
                    $"Material '{line.MaterialCode}': actual count cannot be negative.");
            if (line.UnitFactor <= 0m)
                throw new ArgumentOutOfRangeException(nameof(request),
                    $"Material '{line.MaterialCode}': counting-unit equivalent must be positive.");
            if (line.UnitCostBase < 0m)
                throw new ArgumentOutOfRangeException(nameof(request),
                    $"Material '{line.MaterialCode}': unit cost cannot be negative.");
        }
    }

    /// <summary>Save = issue the entry and/or exit invoice plus the
    /// settlement record, atomically. Zero differences everywhere
    /// still records the settlement, with no invoice at all.</summary>
    public static Result Save(
        Request request,
        Func<string, bool>? hasPermission = null,
        string? actor = null)
    {
        RequirePermission(hasPermission);
        Validate(request);
        var company = Company;
        if (company.Length == 0)
            throw new InvalidOperationException("No current company is selected.");
        var user = string.IsNullOrWhiteSpace(actor)
            ? AppState.CurrentUser?.Username ?? Environment.UserName
            : actor.Trim();

        DocSchema.Ensure();
        MatRepo.EnsureSchema();
        var cs = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("No connection to the current company database.");
        using DbConnection connection = IsPg
            ? new NpgsqlConnection(cs)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(cs));
        connection.Open();
        using var tx = IsPg
            ? connection.BeginTransaction(System.Data.IsolationLevel.Serializable)
            : ((SqliteConnection)connection).BeginTransaction(deferred: false);

        var result = SaveInTx(connection, tx, company, request, user,
            reversalOfId: null);
        tx.Commit();
        return result;
    }

    private static Result SaveInTx(
        DbConnection connection, DbTransaction tx, string company,
        Request request, string user, string? reversalOfId)
    {
        EnsureWarehouseActive(connection, tx, company, request.WarehouseId);
        StkPost.EnsurePeriodOpenForStock(connection, tx, request.SettleDate);
        foreach (var line in request.Lines)
            EnsureStockable(connection, tx, company, line);

        var (entryLines, exitLines) = Plan(request.Lines);
        var settlementId = Guid.NewGuid().ToString("D");
        var settlementNo = NextSettlementNo(connection, tx, company);

        // Entry invoice first, then exit: if the exit cannot post
        // (e.g. live stock no longer covers the shortage) the whole
        // transaction — entry invoice included — rolls back.
        long? entryDocId = null;
        var entryDocNo = string.Empty;
        if (entryLines.Count > 0)
        {
            var doc = BuildDoc(request, InvDocKind.StockIn, entryLines, settlementNo);
            entryDocId = InvRepo.PostStockDocInTx(connection, tx, doc, user);
            entryDocNo = doc.DocNo;
        }
        long? exitDocId = null;
        var exitDocNo = string.Empty;
        if (exitLines.Count > 0)
        {
            var doc = BuildDoc(request, InvDocKind.StockOut, exitLines, settlementNo);
            exitDocId = InvRepo.PostStockDocInTx(connection, tx, doc, user);
            exitDocNo = doc.DocNo;
        }

        InsertSettlement(connection, tx, company, settlementId, settlementNo,
            request, user, entryDocId, entryDocNo, exitDocId, exitDocNo, reversalOfId);
        var lineNo = 0;
        foreach (var line in request.Lines)
        {
            lineNo++;
            var docKind = line.Difference > 0m ? "EXT"
                : line.Difference < 0m ? "ENT" : string.Empty;
            var docId = line.Difference > 0m ? exitDocId
                : line.Difference < 0m ? entryDocId : null;
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO inventory_settlement_lines
                (settlement_id, line_no, company_id, material_id, material_code,
                 material_name, unit, unit_factor, program_qty, actual_qty,
                 difference_qty, doc_kind, doc_id)
                VALUES ($sid, $no, $company, $mid, $mcode, $mname, $unit,
                        $factor, $program, $actual, $diff, $kind, $doc);
                """;
            Add(cmd, "$sid", settlementId);
            Add(cmd, "$no", lineNo);
            Add(cmd, "$company", company);
            Add(cmd, "$mid", line.MaterialId);
            Add(cmd, "$mcode", line.MaterialCode);
            Add(cmd, "$mname", line.MaterialName);
            Add(cmd, "$unit", line.Unit);
            Add(cmd, "$factor", line.UnitFactor);
            Add(cmd, "$program", line.ProgramQty);
            Add(cmd, "$actual", line.ActualQty);
            Add(cmd, "$diff", line.Difference);
            Add(cmd, "$kind", docKind);
            Add(cmd, "$doc", docId);
            cmd.ExecuteNonQuery();
        }
        WriteEvent(connection, tx, company, settlementId,
            reversalOfId is null ? "Created" : "ReversalCreated", user,
            $"entry={entryDocNo}({entryLines.Count}) exit={exitDocNo}({exitLines.Count}) " +
            $"reason={request.Reason.Trim()}");
        return new Result(settlementId, settlementNo,
            entryDocId, entryDocNo, exitDocId, exitDocNo,
            entryLines.Count, exitLines.Count);
    }

    private static InvDoc BuildDoc(
        Request request, InvDocKind kind, IReadOnlyList<Line> lines, string settlementNo)
    {
        var doc = new InvDoc
        {
            Kind = kind,
            DocDate = request.SettleDate.Date,
            WarehouseId = checked((int)request.WarehouseId),
            WarehouseName = request.WarehouseName,
            CurrencyCode = ShellContext.CurrencyCode,
            ExchangeRate = 1m,
            CostCenter = request.CostCenter ?? string.Empty,
            Reference = settlementNo,
            Notes = request.Reason.Trim(),
            GoodsAccountName = InvDoc.DefaultGoodsAccountName(kind),
            Lines = lines.Select(line => new InvLine
            {
                MaterialId = line.MaterialId,
                MaterialCode = line.MaterialCode,
                Description = line.MaterialName,
                Unit = line.Unit,
                // Invoice quantity is the difference magnitude in the
                // counting unit; StkPost multiplies by the unit's
                // equivalent to move base-unit stock.
                Qty = Math.Abs(line.Difference),
                // Internal valuation per counting unit (cost per base
                // unit x equivalent). Never a settlement-table field.
                UnitPrice = decimal.Round(line.UnitCostBase * line.UnitFactor, 6,
                    MidpointRounding.AwayFromZero),
                WarehouseId = checked((int)request.WarehouseId),
                WarehouseName = request.WarehouseName,
                Notes = settlementNo
            }).ToList()
        };
        return doc;
    }

    /// <summary>Compensating reversal: a NEW settlement whose lines
    /// swap program/actual (so entry and exit swap), linked to the
    /// original, which is marked Reversed. The original invoices and
    /// lines are never edited or deleted. One transaction.</summary>
    public static Result Reverse(
        string settlementId,
        string reason,
        DateTime? reversalDate = null,
        Func<string, bool>? hasPermission = null,
        string? actor = null)
    {
        RequirePermission(hasPermission);
        if (string.IsNullOrWhiteSpace(settlementId))
            throw new ArgumentException("A settlement is required.", nameof(settlementId));
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("A reversal reason is required.", nameof(reason));
        var company = Company;
        if (company.Length == 0)
            throw new InvalidOperationException("No current company is selected.");
        var user = string.IsNullOrWhiteSpace(actor)
            ? AppState.CurrentUser?.Username ?? Environment.UserName
            : actor.Trim();

        DocSchema.Ensure();
        MatRepo.EnsureSchema();
        var cs = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("No connection to the current company database.");
        using DbConnection connection = IsPg
            ? new NpgsqlConnection(cs)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(cs));
        connection.Open();
        using var tx = IsPg
            ? connection.BeginTransaction(System.Data.IsolationLevel.Serializable)
            : ((SqliteConnection)connection).BeginTransaction(deferred: false);

        var header = ReadHeader(connection, tx, company, settlementId.Trim())
            ?? throw new InvalidOperationException("Settlement not found.");
        if (string.Equals(header.Status, "Reversed", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Settlement {header.SettlementNo} is already reversed.");
        var stored = ReadLines(connection, tx, company, header.SettlementId);
        if (stored.Count == 0)
            throw new InvalidOperationException(
                $"Settlement {header.SettlementNo} has no lines to reverse.");

        // Internal cost for the compensating entry lines: the live
        // average cost per base unit at reversal time.
        var lines = stored.Select(line => new Line(
            line.MaterialId, line.MaterialCode, line.MaterialName,
            line.Unit, line.UnitFactor,
            ProgramQty: line.ActualQty,
            ActualQty: line.ProgramQty < 0m ? 0m : line.ProgramQty,
            UnitCostBase: LiveAverageCost(connection, tx, company,
                header.WarehouseId, line.MaterialId))).ToList();
        // A negative original program qty cannot become a negative
        // actual count; the compensating difference is preserved by
        // shifting program instead (difference stays exact).
        for (var i = 0; i < lines.Count; i++)
        {
            if (stored[i].ProgramQty < 0m)
                lines[i] = lines[i] with
                {
                    ProgramQty = stored[i].ActualQty - stored[i].ProgramQty,
                    ActualQty = 0m
                };
        }

        var request = new Request(
            header.WarehouseId, header.WarehouseName,
            (reversalDate ?? DateTime.Today).Date,
            header.DateFrom, header.DateTo, header.CostCenter,
            reason.Trim(), lines);
        Validate(request);
        var result = SaveInTx(connection, tx, company, request, user,
            reversalOfId: header.SettlementId);

        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = IsPg
                ? """
                  UPDATE inventory_settlements
                  SET status='Reversed', reversed_by_id=$by, reversed_by=$user,
                      reversed_at=NOW(), reversal_reason=$reason
                  WHERE settlement_id=$id AND company_id=$company AND status<>'Reversed';
                  """
                : """
                  UPDATE inventory_settlements
                  SET status='Reversed', reversed_by_id=$by, reversed_by=$user,
                      reversed_at=datetime('now'), reversal_reason=$reason
                  WHERE settlement_id=$id AND company_id=$company AND status<>'Reversed';
                  """;
            Add(cmd, "$by", result.SettlementId);
            Add(cmd, "$user", user);
            Add(cmd, "$reason", reason.Trim());
            Add(cmd, "$id", header.SettlementId);
            Add(cmd, "$company", company);
            if (cmd.ExecuteNonQuery() != 1)
                throw new InvalidOperationException(
                    $"Settlement {header.SettlementNo} is already reversed.");
        }
        WriteEvent(connection, tx, company, header.SettlementId, "Reversed", user,
            $"by={result.SettlementNo} reason={reason.Trim()}");
        tx.Commit();
        return result;
    }

    public static IReadOnlyList<Header> ListRecent(int limit = 50)
    {
        var company = Company;
        if (company.Length == 0) return Array.Empty<Header>();
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs)) return Array.Empty<Header>();
        using DbConnection connection = IsPg
            ? new NpgsqlConnection(cs)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(cs));
        connection.Open();
        if (!TableExists(connection)) return Array.Empty<Header>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT settlement_id, settlement_no, warehouse_id, warehouse_name,
                   settle_date, date_from, date_to, cost_center, reason, status,
                   entry_doc_id, entry_doc_no, exit_doc_id, exit_doc_no,
                   reversal_of_id, reversed_by_id, created_by
            FROM inventory_settlements
            WHERE company_id=$company AND {NotDeleted}
            ORDER BY created_at DESC, settlement_no DESC
            LIMIT $limit;
            """;
        Add(cmd, "$company", company);
        Add(cmd, "$limit", Math.Clamp(limit, 1, 500));
        var rows = new List<Header>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) rows.Add(ReadHeaderRow(reader));
        return rows;
    }

    public static (Header? Header, IReadOnlyList<StoredLine> Lines) Load(string settlementId)
    {
        var company = Company;
        var cs = DatabaseRuntime.GetConnectionString();
        if (company.Length == 0 || string.IsNullOrWhiteSpace(cs) ||
            string.IsNullOrWhiteSpace(settlementId))
            return (null, Array.Empty<StoredLine>());
        using DbConnection connection = IsPg
            ? new NpgsqlConnection(cs)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(cs));
        connection.Open();
        if (!TableExists(connection)) return (null, Array.Empty<StoredLine>());
        var header = ReadHeader(connection, null, company, settlementId.Trim());
        if (header is null) return (null, Array.Empty<StoredLine>());
        return (header, ReadLines(connection, null, company, header.SettlementId));
    }

    private static string NotDeleted => IsPg ? "is_deleted = FALSE" : "is_deleted = 0";

    private static bool TableExists(DbConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = IsPg
            ? "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = current_schema() AND table_name = 'inventory_settlements'"
            : "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='inventory_settlements'";
        return Convert.ToInt64(cmd.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture) == 1;
    }

    private static Header? ReadHeader(
        DbConnection connection, DbTransaction? tx, string company, string settlementId)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            SELECT settlement_id, settlement_no, warehouse_id, warehouse_name,
                   settle_date, date_from, date_to, cost_center, reason, status,
                   entry_doc_id, entry_doc_no, exit_doc_id, exit_doc_no,
                   reversal_of_id, reversed_by_id, created_by
            FROM inventory_settlements
            WHERE settlement_id=$id AND company_id=$company AND {NotDeleted}
            {(IsPg && tx is not null ? "FOR UPDATE" : string.Empty)};
            """;
        Add(cmd, "$id", settlementId);
        Add(cmd, "$company", company);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadHeaderRow(reader) : null;
    }

    private static Header ReadHeaderRow(DbDataReader reader)
    {
        static string Text(DbDataReader r, int i)
            => r.IsDBNull(i) ? string.Empty
                : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? string.Empty;
        static long? LongOrNull(DbDataReader r, int i)
            => r.IsDBNull(i) ? null
                : Convert.ToInt64(r.GetValue(i), CultureInfo.InvariantCulture);
        static DateTime Date(DbDataReader r, int i)
            => DateTime.Parse(Text(r, i), CultureInfo.InvariantCulture);
        static DateTime? DateOrNull(DbDataReader r, int i)
            => r.IsDBNull(i) ? null : Date(r, i);
        return new Header(
            Text(reader, 0), Text(reader, 1),
            Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture),
            Text(reader, 3), Date(reader, 4), DateOrNull(reader, 5),
            DateOrNull(reader, 6), Text(reader, 7), Text(reader, 8),
            Text(reader, 9), LongOrNull(reader, 10), Text(reader, 11),
            LongOrNull(reader, 12), Text(reader, 13),
            reader.IsDBNull(14) ? null : Text(reader, 14),
            reader.IsDBNull(15) ? null : Text(reader, 15),
            Text(reader, 16));
    }

    private static List<StoredLine> ReadLines(
        DbConnection connection, DbTransaction? tx, string company, string settlementId)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT material_id, material_code, material_name, unit, unit_factor,
                   program_qty, actual_qty, difference_qty, doc_kind, doc_id
            FROM inventory_settlement_lines
            WHERE settlement_id=$id AND company_id=$company
            ORDER BY line_no;
            """;
        Add(cmd, "$id", settlementId);
        Add(cmd, "$company", company);
        var rows = new List<StoredLine>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new StoredLine(
                Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty,
                Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? string.Empty,
                Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? string.Empty,
                Dec(reader, 4), Dec(reader, 5), Dec(reader, 6), Dec(reader, 7),
                Convert.ToString(reader.GetValue(8), CultureInfo.InvariantCulture) ?? string.Empty,
                reader.IsDBNull(9) ? null
                    : Convert.ToInt64(reader.GetValue(9), CultureInfo.InvariantCulture)));
        }
        return rows;
    }

    private static decimal Dec(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? 0m
            : Convert.ToDecimal(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static decimal LiveAverageCost(
        DbConnection connection, DbTransaction tx, string company,
        long warehouseId, long materialId)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            SELECT COALESCE(average_cost, 0) FROM material_stock_balances
            WHERE company_id=$company AND warehouse_id=$wh AND material_id=$mid
              AND {NotDeleted}
            LIMIT 1;
            """;
        Add(cmd, "$company", company);
        Add(cmd, "$wh", warehouseId);
        Add(cmd, "$mid", materialId);
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? 0m
            : Math.Max(0m, Convert.ToDecimal(value, CultureInfo.InvariantCulture));
    }

    private static void EnsureWarehouseActive(
        DbConnection connection, DbTransaction tx, string company, long warehouseId)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            SELECT COUNT(*) FROM warehouses
            WHERE company_id=$company AND warehouse_id=$id
              AND {NotDeleted}
              AND {(IsPg ? "is_active = TRUE" : "CAST(is_active AS TEXT) IN ('1', 'true', 'True')")};
            """;
        Add(cmd, "$company", company);
        Add(cmd, "$id", warehouseId);
        if (Convert.ToInt64(cmd.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture) != 1)
            throw new InvalidOperationException(
                "The selected warehouse is unavailable or inactive.");
    }

    private static void EnsureStockable(
        DbConnection connection, DbTransaction tx, string company, Line line)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        // Same stockable definition as MatRepo.LoadStockRows: service /
        // non-stock / deleted materials never enter settlement lines.
        cmd.CommandText = IsPg
            ? """
              SELECT COUNT(*) FROM materials
              WHERE company_id=$company AND material_id=$id AND is_deleted = FALSE
                AND (is_stocked IS NULL OR is_stocked = TRUE)
                AND (is_service IS NULL OR is_service = FALSE)
                AND LOWER(COALESCE(item_type, '')) <> 'service';
              """
            : """
              SELECT COUNT(*) FROM materials
              WHERE company_id=$company AND material_id=$id
                AND CAST(is_deleted AS TEXT) IN ('0', 'false')
                AND (is_stocked IS NULL OR CAST(is_stocked AS TEXT) IN ('1', 'true', 'True'))
                AND (is_service IS NULL OR CAST(is_service AS TEXT) IN ('0', 'false', 'False'))
                AND LOWER(COALESCE(item_type, '')) <> 'service';
              """;
        Add(cmd, "$company", company);
        Add(cmd, "$id", line.MaterialId);
        if (Convert.ToInt64(cmd.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture) != 1)
            throw new InvalidOperationException(
                $"Material '{line.MaterialCode}' is a service/non-stock material or is unavailable; it never enters settlement stock lines.");
    }

    private static string NextSettlementNo(
        DbConnection connection, DbTransaction tx, string company)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT settlement_no FROM inventory_settlements
            WHERE company_id=$company AND settlement_no LIKE 'STL-%';
            """;
        Add(cmd, "$company", company);
        long maximum = 0;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var existing = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
            var dash = existing.LastIndexOf('-');
            if (dash >= 0 && long.TryParse(existing.AsSpan(dash + 1),
                    NumberStyles.None, CultureInfo.InvariantCulture, out var suffix))
                maximum = Math.Max(maximum, suffix);
        }
        return $"STL-{(maximum + 1).ToString(CultureInfo.InvariantCulture)}";
    }

    private static void InsertSettlement(
        DbConnection connection, DbTransaction tx, string company,
        string settlementId, string settlementNo, Request request, string user,
        long? entryDocId, string entryDocNo, long? exitDocId, string exitDocNo,
        string? reversalOfId)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        var date = IsPg ? "CAST($date AS date)" : "$date";
        var from = IsPg ? "CAST($from AS date)" : "$from";
        var to = IsPg ? "CAST($to AS date)" : "$to";
        cmd.CommandText = $"""
            INSERT INTO inventory_settlements
            (settlement_id, company_id, settlement_no, warehouse_id, warehouse_name,
             settle_date, date_from, date_to, cost_center, reason, status,
             entry_doc_id, entry_doc_no, exit_doc_id, exit_doc_no,
             reversal_of_id, created_by, is_deleted)
            VALUES ($sid, $company, $no, $wh, $whname,
                    {date}, {from}, {to}, $cc, $reason, 'Posted',
                    $entryId, $entryNo, $exitId, $exitNo,
                    $reversalOf, $user, {(IsPg ? "FALSE" : "0")});
            """;
        Add(cmd, "$sid", settlementId);
        Add(cmd, "$company", company);
        Add(cmd, "$no", settlementNo);
        Add(cmd, "$wh", request.WarehouseId);
        Add(cmd, "$whname", request.WarehouseName ?? string.Empty);
        Add(cmd, "$date", request.SettleDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add(cmd, "$from", request.DateFrom?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add(cmd, "$to", request.DateTo?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add(cmd, "$cc", request.CostCenter ?? string.Empty);
        Add(cmd, "$reason", request.Reason.Trim());
        Add(cmd, "$entryId", entryDocId);
        Add(cmd, "$entryNo", entryDocNo);
        Add(cmd, "$exitId", exitDocId);
        Add(cmd, "$exitNo", exitDocNo);
        Add(cmd, "$reversalOf", reversalOfId);
        Add(cmd, "$user", user);
        cmd.ExecuteNonQuery();
    }

    private static void WriteEvent(
        DbConnection connection, DbTransaction tx, string company,
        string settlementId, string eventType, string actor, string details)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO inventory_settlement_events
            (event_id, settlement_id, company_id, event_type, actor, details)
            VALUES ($id, $sid, $company, $type, $actor, $details);
            """;
        Add(cmd, "$id", Guid.NewGuid().ToString("D"));
        Add(cmd, "$sid", settlementId);
        Add(cmd, "$company", company);
        Add(cmd, "$type", eventType);
        Add(cmd, "$actor", actor);
        Add(cmd, "$details", details);
        cmd.ExecuteNonQuery();
    }

    private static void Add(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }
}
