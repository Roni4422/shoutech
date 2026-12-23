using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Domain;

namespace ShouTech.App.Services;

/// <summary>
/// GRNI period-end closing reconciliation, saved and approved (P1).
///
/// The GRNI report (GrniWin) recomputes the open-receipt vs GL 2203
/// tie-out live for any as-of date; a closing FREEZES that tie-out for
/// one period-end boundary so the period-end evidence survives later
/// receipts/invoices and can be approved (locked) by a supervisor:
///
///  - SaveDraftAsync recomputes the reconciliation on the SAME
///    boundary contract as GrniWin (receipts, matches, returns and
///    GL 2203 all cut at the as-of date; an optional from-date bounds
///    both sides alike), cross-checks the detail rows against the
///    control figure, and stores the result as a Draft. Re-saving the
///    same (from, period-end) boundary refreshes the draft; a boundary
///    that is already Approved can never be re-saved over.
///  - ApproveAsync locks a Draft (status Approved, approver + stamp).
///    Approved closings are immutable through this service.
///  - ListAsync is the report-window / RptRun source shape.
///
/// Persistence: grni_closings (migration 174, SQLite + PostgreSQL).
/// Company scope is the company CODE (the parties/report convention);
/// the underlying GRNI queries resolve the dual document keys.
/// Writes are parameterized and transactional; failures surface as
/// cataloged AppError (DB-1005) after central reporting, like RptQuery.
/// </summary>
public static class GrniClose
{
    public const string StatusDraft = "Draft";
    public const string StatusApproved = "Approved";

    private static string Company => AppState.CurrentCompanyCode ?? string.Empty;
    private static bool IsPg => DatabaseRuntime.IsPostgreSql();

    /// <summary>Saved closings whose period-end falls in [from, to],
    /// newest first. Row keys match the GrniCloseWin columns.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ListAsync(
        DateTime from, DateTime to, CancellationToken ct)
    {
        const string sql = """
            SELECT closing_id AS ClosingId,
                   period_end AS PeriodEnd,
                   from_date AS FromDate,
                   open_receipt_base AS OpenReceiptBase,
                   gl_balance_base AS GlBalanceBase,
                   difference_base AS DifferenceBase,
                   open_line_count AS OpenLineCount,
                   status AS Status,
                   COALESCE(note, '') AS Note,
                   COALESCE(created_by, '') AS CreatedBy,
                   created_at AS CreatedAt,
                   COALESCE(approved_by, '') AS ApprovedBy,
                   approved_at AS ApprovedAt
            FROM grni_closings
            WHERE company_id = $company
              AND CAST(is_deleted AS TEXT) IN ('0', 'false')
              AND period_end >= $from AND period_end <= $to
            ORDER BY period_end DESC, closing_id DESC;
            """;
        return await QueryAsync(sql, ct,
            ("$company", Company),
            ("$from", Fmt(from)),
            ("$to", Fmt(to)));
    }

    /// <summary>
    /// Computes the tie-out at the boundary and saves it as a Draft
    /// (insert, or refresh the existing Draft for the same boundary).
    /// Returns the closing id. Throws InvalidOperationException when
    /// the boundary is already Approved, and when the detail rows do
    /// not explain the control figure (a defect, never saved over).
    /// </summary>
    public static async Task<long> SaveDraftAsync(
        DateTime? from, DateTime asOf, string? note, string user, CancellationToken ct)
    {
        if (!AppHost.Permissions.Require(PermCat.Purchasing.GrniManage, "PURCHASING"))
            throw new InvalidOperationException("Permission denied: GRNI closing management.");
        if (from.HasValue && from.Value.Date > asOf.Date)
            throw new InvalidOperationException("The GRNI closing start date cannot be after the period-end date.");
        if (string.IsNullOrWhiteSpace(Company))
            throw new AppError(ErrorCodes.DatabaseNotInitialized, "No company is open for the GRNI closing.");

        var reconciliation = await RptQuery.GoodsReceivedNotInvoicedReconciliationAsync(from, asOf, ct);
        var openReceiptBase = reconciliation.Sum(r => Dec(r.GetValueOrDefault("OpenReceiptBase")));
        var glBalanceBase = reconciliation.Sum(r => Dec(r.GetValueOrDefault("GlBalanceBase")));
        var differenceBase = reconciliation.Sum(r => Dec(r.GetValueOrDefault("DifferenceBase")));

        // Cross-check: the open detail lines on the same boundary must
        // explain the receipt-side control figure exactly (rounding to
        // cents). If they do not, saving would freeze a tie-out nobody
        // can drill into — refuse instead.
        var detail = await RptQuery.GoodsReceivedNotInvoicedAsync(from ?? DateTime.MinValue, asOf, ct);
        var openLines = detail.Where(r => Dec(r.GetValueOrDefault("RemainingQty")) > 0m).ToList();
        var detailBase = openLines.Sum(r => Dec(r.GetValueOrDefault("RemainingBaseAmount")));
        if (Math.Abs(detailBase - openReceiptBase) > 0.01m)
            throw new InvalidOperationException(
                $"GRNI detail ({detailBase:N2}) does not explain the open-receipt control ({openReceiptBase:N2}); closing not saved.");

        var periodEnd = Fmt(asOf);
        var fromDate = from.HasValue ? Fmt(from.Value) : null;
        long closingId;
        await using (var connection = Open())
        {
            await using var tx = await connection.BeginTransactionAsync(ct);
            try
            {
                var existing = await ScalarAsync(connection, tx, """
                    SELECT closing_id FROM grni_closings
                    WHERE company_id = $company AND period_end = $periodEnd
                      AND COALESCE(from_date, '') = COALESCE($fromDate, '')
                      AND CAST(is_deleted AS TEXT) IN ('0', 'false');
                    """, ct,
                    ("$company", Company), ("$periodEnd", periodEnd), ("$fromDate", fromDate));
                if (existing is not null)
                {
                    closingId = Convert.ToInt64(existing, CultureInfo.InvariantCulture);
                    var updated = await ExecuteAsync(connection, tx, $"""
                        UPDATE grni_closings
                        SET open_receipt_base = $openBase,
                            gl_balance_base = $glBase,
                            difference_base = $diffBase,
                            open_line_count = $lineCount,
                            note = $note,
                            updated_by = $user,
                            updated_at = {Now}
                        WHERE closing_id = $id AND company_id = $company AND status = '{StatusDraft}';
                        """, ct,
                        ("$openBase", openReceiptBase), ("$glBase", glBalanceBase),
                        ("$diffBase", differenceBase), ("$lineCount", openLines.Count),
                        ("$note", NullIfBlank(note)), ("$user", user),
                        ("$id", closingId), ("$company", Company));
                    if (updated == 0)
                        throw new InvalidOperationException(
                            $"The GRNI closing for {periodEnd} is already approved and cannot be changed.");
                }
                else
                {
                    var inserted = await ScalarAsync(connection, tx, $"""
                        INSERT INTO grni_closings
                            (company_id, period_end, from_date, open_receipt_base,
                             gl_balance_base, difference_base, open_line_count,
                             status, note, created_by)
                        VALUES
                            ($company, $periodEnd, $fromDate, $openBase,
                             $glBase, $diffBase, $lineCount,
                             '{StatusDraft}', $note, $user)
                        {(IsPg ? "RETURNING closing_id" : "; SELECT last_insert_rowid()")};
                        """, ct,
                        ("$company", Company), ("$periodEnd", periodEnd), ("$fromDate", fromDate),
                        ("$openBase", openReceiptBase), ("$glBase", glBalanceBase),
                        ("$diffBase", differenceBase), ("$lineCount", openLines.Count),
                        ("$note", NullIfBlank(note)), ("$user", user));
                    closingId = Convert.ToInt64(inserted, CultureInfo.InvariantCulture);
                }
                await tx.CommitAsync(ct);
            }
            catch
            {
                await tx.RollbackAsync(ct);
                throw;
            }
        }

        await AuditAsync(user, "GrniClosingSaved",
            $"period-end {periodEnd} open {openReceiptBase:N2} gl {glBalanceBase:N2} diff {differenceBase:N2} lines {openLines.Count}");
        return closingId;
    }

    /// <summary>Locks a Draft closing as Approved. Approving an
    /// already-approved (or missing) closing is an error, never a
    /// silent no-op.</summary>
    public static async Task ApproveAsync(long closingId, string user, CancellationToken ct)
    {
        if (!AppHost.Permissions.Require(PermCat.Purchasing.GrniApprove, "PURCHASING"))
            throw new InvalidOperationException("Permission denied: GRNI closing approval.");
        int updated;
        await using (var connection = Open())
        {
            updated = await ExecuteAsync(connection, null, $"""
                UPDATE grni_closings
                SET status = '{StatusApproved}',
                    approved_by = $user,
                    approved_at = {Now},
                    updated_by = $user,
                    updated_at = {Now}
                WHERE closing_id = $id AND company_id = $company
                  AND status = '{StatusDraft}'
                  AND COALESCE(created_by, '') <> $user
                  AND CAST(is_deleted AS TEXT) IN ('0', 'false');
                """, ct,
                ("$user", user), ("$id", closingId), ("$company", Company));
        }
        if (updated == 0)
            throw new InvalidOperationException(
                "Only a draft GRNI closing of the open company can be approved, and never by its creator; it may already be approved.");
        await AuditAsync(user, "GrniClosingApproved", $"closing {closingId}");
    }

    // ------------------------------------------------------------------

    private static string Now => IsPg ? "NOW()" : "CURRENT_TIMESTAMP";
    private static string Fmt(DateTime v) => v.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static decimal Dec(object? v)
        => v is null ? 0m : Convert.ToDecimal(v, CultureInfo.InvariantCulture);
    private static string? NullIfBlank(string? v)
        => string.IsNullOrWhiteSpace(v) ? null : v.Trim();

    private static async Task AuditAsync(string user, string action, string details)
    {
        // AppHost.Audit is wired at startup; headless harnesses may not
        // have it, and an audit miss must never fail the closing itself
        // (the row carries created/approved stamps regardless).
        if (AppHost.Audit is { } audit)
            await audit.LogUserActionAsync(user, action, details);
    }

    private static DbConnection Open()
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            throw new AppError(ErrorCodes.DatabaseNotInitialized,
                "No database connection is configured for the GRNI closing.");
        DbConnection connection = IsPg
            ? new ShouTech.Infrastructure.GuardedPgConnection(cs)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(cs));
        connection.Open();
        return connection;
    }

    private static DbCommand Command(
        DbConnection connection, DbTransaction? tx, string sql,
        (string Name, object? Value)[] args)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        if (tx is not null)
            command.Transaction = tx;
        foreach (var (name, value) in args)
        {
            var p = command.CreateParameter();
            p.ParameterName = name;
            p.Value = value ?? DBNull.Value;
            command.Parameters.Add(p);
        }
        return command;
    }

    private static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> QueryAsync(
        string sql, CancellationToken ct, params (string Name, object? Value)[] args)
    {
        try
        {
            await using var connection = Open();
            await using var command = Command(connection, null, sql, args);
            var result = new List<IReadOnlyDictionary<string, object?>>();
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < reader.FieldCount; i++)
                    row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                result.Add(row);
            }
            return result;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { throw Report(ex, "GrniClose.QueryAsync"); }
    }

    private static async Task<object?> ScalarAsync(
        DbConnection connection, DbTransaction tx, string sql, CancellationToken ct,
        params (string Name, object? Value)[] args)
    {
        try
        {
            await using var command = Command(connection, tx, sql, args);
            var value = await command.ExecuteScalarAsync(ct);
            return value is DBNull ? null : value;
        }
        catch (OperationCanceledException) { throw; }
        catch (InvalidOperationException) { throw; }
        catch (Exception ex) { throw Report(ex, "GrniClose.ScalarAsync"); }
    }

    private static async Task<int> ExecuteAsync(
        DbConnection connection, DbTransaction? tx, string sql, CancellationToken ct,
        params (string Name, object? Value)[] args)
    {
        try
        {
            await using var command = Command(connection, tx, sql, args);
            return await command.ExecuteNonQueryAsync(ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { throw Report(ex, "GrniClose.ExecuteAsync"); }
    }

    private static AppError Report(Exception ex, string where)
    {
        AppHost.Errors.Report(ErrorCodes.DatabaseQueryFailed, ex, where);
        return new AppError(ErrorCodes.DatabaseQueryFailed, "A database operation failed.", ex);
    }
}
