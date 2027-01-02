// ========================================================================
// FILE: Reporting/Pivot.cs
// PROJECT: SHOUTECH ERP — report analysis (pivot + chart) engine and
//          saved analysis views over the already-filtered report /
//          designer dataset. Original ShouTech implementation; the
//          pattern (dimensions x measures, slicers, drillthrough,
//          saved views) follows the reviewed benchmark behaviour in
//          docs/ANALYSIS_2026-12-09.md, no external code is used.
// ========================================================================
#nullable enable

using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Reporting
{
    public enum PivotAgg { Sum, Count, Average, Min, Max }
    public enum PivotBucket { None, Day, Week, Month, Quarter, Year }
    public enum PivotSort { LabelAscending, LabelDescending, ValueDescending, ValueAscending }
    public enum PivotChart { Column, Bar, Line, Pie }
    public enum PivotCond { None, DataBars, ColorScale, NegativeRed }

    /// <summary>Serializable analysis specification; persisted verbatim
    /// (JSON) in a saved analysis view.</summary>
    public sealed class PivotSpec
    {
        public string RowField { get; set; } = string.Empty;
        public string ColField { get; set; } = string.Empty;
        public string MeasureField { get; set; } = string.Empty;
        public PivotAgg Aggregate { get; set; } = PivotAgg.Sum;
        public PivotBucket Bucket { get; set; } = PivotBucket.None;
        public PivotSort Sort { get; set; } = PivotSort.LabelAscending;
        public PivotChart Chart { get; set; } = PivotChart.Column;
        public PivotCond Conditional { get; set; } = PivotCond.DataBars;
        public string SlicerField { get; set; } = string.Empty;
        public List<string> SlicerValues { get; set; } = new();

        public PivotSpec Clone() => new()
        {
            RowField = RowField, ColField = ColField,
            MeasureField = MeasureField, Aggregate = Aggregate,
            Bucket = Bucket, Sort = Sort, Chart = Chart,
            Conditional = Conditional, SlicerField = SlicerField,
            SlicerValues = new List<string>(SlicerValues)
        };

        public string ToJson() => JsonSerializer.Serialize(this);

        public static PivotSpec FromJson(string json)
        {
            try
            {
                return JsonSerializer.Deserialize<PivotSpec>(json) ?? new PivotSpec();
            }
            catch (JsonException ex)
            {
                throw new AppError(ErrorCodes.WindowOperationFailed,
                    "Saved analysis view is not readable.", ex);
            }
        }
    }

    /// <summary>One computed pivot: ordered dimension labels, cell
    /// values (null = no source rows), totals, and the source rows
    /// behind every cell for drillthrough.</summary>
    public sealed class PivotResult
    {
        public required IReadOnlyList<string> RowLabels { get; init; }
        public required IReadOnlyList<string> ColLabels { get; init; }
        public required IReadOnlyDictionary<(string Row, string Col), decimal?> Cells { get; init; }
        public required IReadOnlyDictionary<string, decimal?> RowTotals { get; init; }
        public required IReadOnlyDictionary<string, decimal?> ColTotals { get; init; }
        public decimal? GrandTotal { get; init; }
        public required IReadOnlyDictionary<(string Row, string Col),
            IReadOnlyList<IReadOnlyDictionary<string, object?>>> SourceRows { get; init; }
        public int FilteredRowCount { get; init; }

        public decimal? Cell(string row, string col)
            => Cells.TryGetValue((row, col), out var v) ? v : null;
    }

    public static class Pivot
    {
        /// <summary>Display label for a missing dimension value; the
        /// caller localizes it, the engine stays language-neutral.</summary>
        public const string Blank = "\u0001blank";

        public static PivotResult Build(
            IReadOnlyList<IReadOnlyDictionary<string, object?>> rows,
            PivotSpec spec)
        {
            ArgumentNullException.ThrowIfNull(rows);
            ArgumentNullException.ThrowIfNull(spec);
            if (string.IsNullOrWhiteSpace(spec.RowField))
                throw new AppError(ErrorCodes.WindowOperationFailed,
                    "Analysis needs a row dimension.");
            if (spec.Aggregate != PivotAgg.Count &&
                string.IsNullOrWhiteSpace(spec.MeasureField))
                throw new AppError(ErrorCodes.WindowOperationFailed,
                    "Analysis needs a measure field.");

            var filtered = rows.Where(r => PassesSlicer(r, spec)).ToList();
            var groups = new Dictionary<(string, string),
                List<IReadOnlyDictionary<string, object?>>>();
            foreach (var row in filtered)
            {
                var key = (Dimension(row, spec.RowField, spec.Bucket),
                           string.IsNullOrWhiteSpace(spec.ColField)
                               ? string.Empty
                               : Dimension(row, spec.ColField, spec.Bucket));
                if (!groups.TryGetValue(key, out var list))
                    groups[key] = list = new();
                list.Add(row);
            }

            var cells = groups.ToDictionary(
                g => g.Key, g => Aggregate(g.Value, spec));
            var rowLabels = Order(
                groups.Keys.Select(k => k.Item1).Distinct(),
                label => Total(groups.Where(g => g.Key.Item1 == label)
                    .SelectMany(g => g.Value), spec), spec.Sort);
            var colLabels = Order(
                groups.Keys.Select(k => k.Item2).Distinct(),
                label => Total(groups.Where(g => g.Key.Item2 == label)
                    .SelectMany(g => g.Value), spec), spec.Sort);

            return new PivotResult
            {
                RowLabels = rowLabels,
                ColLabels = colLabels,
                Cells = cells,
                RowTotals = rowLabels.ToDictionary(l => l,
                    l => Total(groups.Where(g => g.Key.Item1 == l)
                        .SelectMany(g => g.Value), spec)),
                ColTotals = colLabels.ToDictionary(l => l,
                    l => Total(groups.Where(g => g.Key.Item2 == l)
                        .SelectMany(g => g.Value), spec)),
                GrandTotal = Total(filtered, spec),
                SourceRows = groups.ToDictionary(
                    g => g.Key,
                    g => (IReadOnlyList<IReadOnlyDictionary<string, object?>>)g.Value),
                FilteredRowCount = filtered.Count
            };
        }

        private static decimal? Total(
            IEnumerable<IReadOnlyDictionary<string, object?>> rows, PivotSpec spec)
            => Aggregate(rows.ToList(), spec);

        private static decimal? Aggregate(
            List<IReadOnlyDictionary<string, object?>> rows, PivotSpec spec)
        {
            if (rows.Count == 0)
                return null;
            if (spec.Aggregate == PivotAgg.Count)
                return rows.Count;
            var values = new List<decimal>();
            foreach (var row in rows)
            {
                if (row.TryGetValue(spec.MeasureField, out var raw) &&
                    TryDecimal(raw, out var d))
                    values.Add(d);
            }
            if (values.Count == 0)
                return null;
            return spec.Aggregate switch
            {
                PivotAgg.Sum => values.Sum(),
                PivotAgg.Average => values.Average(),
                PivotAgg.Min => values.Min(),
                PivotAgg.Max => values.Max(),
                _ => values.Sum()
            };
        }

        private static List<string> Order(
            IEnumerable<string> labels, Func<string, decimal?> total, PivotSort sort)
        {
            var list = labels.ToList();
            return sort switch
            {
                PivotSort.LabelDescending => list
                    .OrderByDescending(l => l, StringComparer.CurrentCulture).ToList(),
                PivotSort.ValueDescending => list
                    .OrderByDescending(l => total(l) ?? decimal.MinValue)
                    .ThenBy(l => l, StringComparer.CurrentCulture).ToList(),
                PivotSort.ValueAscending => list
                    .OrderBy(l => total(l) ?? decimal.MaxValue)
                    .ThenBy(l => l, StringComparer.CurrentCulture).ToList(),
                _ => list.OrderBy(l => l, StringComparer.CurrentCulture).ToList()
            };
        }

        private static bool PassesSlicer(
            IReadOnlyDictionary<string, object?> row, PivotSpec spec)
        {
            if (string.IsNullOrWhiteSpace(spec.SlicerField) ||
                spec.SlicerValues.Count == 0)
                return true;
            var value = Dimension(row, spec.SlicerField, PivotBucket.None);
            return spec.SlicerValues.Contains(value, StringComparer.Ordinal);
        }

        /// <summary>Distinct slicer values present in the dataset,
        /// label-sorted, for the slicer list.</summary>
        public static IReadOnlyList<string> DistinctValues(
            IReadOnlyList<IReadOnlyDictionary<string, object?>> rows, string field)
            => rows.Select(r => Dimension(r, field, PivotBucket.None))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(v => v, StringComparer.CurrentCulture)
                .ToList();

        public static string Dimension(
            IReadOnlyDictionary<string, object?> row, string field, PivotBucket bucket)
        {
            if (!row.TryGetValue(field, out var raw) || raw is null or DBNull)
                return Blank;
            if (bucket != PivotBucket.None && TryDate(raw, out var date))
                return BucketLabel(date, bucket);
            return raw switch
            {
                DateTime dt => dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                bool b => b ? "1" : "0",
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                _ => raw.ToString() ?? Blank
            } is { Length: > 0 } text ? LangDirSv.WesternDigits(text) : Blank;
        }

        public static string BucketLabel(DateTime date, PivotBucket bucket)
            => bucket switch
            {
                PivotBucket.Day => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                PivotBucket.Week => string.Create(CultureInfo.InvariantCulture,
                    $"{ISOWeek.GetYear(date)}-W{ISOWeek.GetWeekOfYear(date):00}"),
                PivotBucket.Month => date.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                PivotBucket.Quarter => string.Create(CultureInfo.InvariantCulture,
                    $"{date.Year}-Q{(date.Month - 1) / 3 + 1}"),
                PivotBucket.Year => date.Year.ToString(CultureInfo.InvariantCulture),
                _ => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            };

        public static bool TryDate(object? raw, out DateTime date)
        {
            switch (raw)
            {
                case DateTime dt: date = dt; return true;
                case DateOnly d: date = d.ToDateTime(TimeOnly.MinValue); return true;
                case string s when DateTime.TryParse(s, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var parsed):
                    date = parsed; return true;
                default: date = default; return false;
            }
        }

        public static bool TryDecimal(object? raw, out decimal value)
        {
            value = 0m;
            switch (raw)
            {
                case null or DBNull: return false;
                case decimal d: value = d; return true;
                case double db when double.IsFinite(db): value = (decimal)db; return true;
                case float f when float.IsFinite(f): value = (decimal)f; return true;
                case int i: value = i; return true;
                case long l: value = l; return true;
                case short s: value = s; return true;
                case byte b: value = b; return true;
                case string str when decimal.TryParse(str,
                    NumberStyles.Number, CultureInfo.InvariantCulture, out var p):
                    value = p; return true;
                case string str when decimal.TryParse(LangDirSv.WesternDigits(str),
                    NumberStyles.Number, CultureInfo.CurrentCulture, out var p2):
                    value = p2; return true;
                default: return false;
            }
        }
    }

    /// <summary>One saved analysis view (migration 157).</summary>
    public sealed class AnalysisView
    {
        public required string Id { get; init; }
        public required string Name { get; init; }
        public required string OwnerUser { get; init; }
        public bool IsShared { get; init; }
        public required PivotSpec Spec { get; init; }
    }

    /// <summary>
    /// Saved analysis views in the company database (SQLite +
    /// PostgreSQL, parameterized SQL, transactional writes, owner or
    /// shared visibility, audit through the central audit service).
    /// Permission checks stay with the caller (PermCat.Reporting).
    /// </summary>
    public static class AnalysisRepo
    {
        private static bool IsPg => DatabaseRuntime.IsPostgreSql();

        private static DbConnection Open()
        {
            var cs = DatabaseRuntime.GetConnectionString()
                ?? throw new AppError(ErrorCodes.DatabaseNotInitialized,
                    "Database connection is not configured.");
            return IsPg
                ? new ShouTech.Infrastructure.GuardedPgConnection(cs)
                : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(cs));
        }

        private static DbCommand Cmd(DbConnection db, DbTransaction? tx,
            string sql, params (string Name, object? Value)[] parameters)
        {
            var cmd = db.CreateCommand();
            cmd.CommandText = sql;
            cmd.Transaction = tx;
            foreach (var (name, value) in parameters)
            {
                var p = cmd.CreateParameter();
                p.ParameterName = name;
                p.Value = value ?? DBNull.Value;
                cmd.Parameters.Add(p);
            }
            return cmd;
        }

        public static async Task<IReadOnlyList<AnalysisView>> ListAsync(
            string companyId, string reportKey, string userName,
            CancellationToken ct = default)
        {
            await using var db = Open();
            await db.OpenAsync(ct);
            await using var cmd = Cmd(db, null, """
                SELECT id, view_name, owner_user, is_shared, spec_json
                FROM report_analysis_views
                WHERE company_id = @company AND report_key = @report
                  AND (owner_user = @user OR is_shared = @shared)
                ORDER BY view_name
                """,
                ("@company", companyId), ("@report", reportKey),
                ("@user", userName), ("@shared", IsPg ? true : 1));
            var result = new List<AnalysisView>();
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                result.Add(new AnalysisView
                {
                    Id = reader.GetString(0),
                    Name = reader.GetString(1),
                    OwnerUser = reader.GetString(2),
                    IsShared = Convert.ToBoolean(reader.GetValue(3),
                        CultureInfo.InvariantCulture),
                    Spec = PivotSpec.FromJson(reader.GetString(4))
                });
            }
            return result;
        }

        /// <summary>Creates or replaces the owner's view of the same
        /// name for this report, in one transaction.</summary>
        public static async Task SaveAsync(
            string companyId, string reportKey, string userName,
            string name, bool shared, PivotSpec spec,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new AppError(ErrorCodes.WindowOperationFailed,
                    "Analysis view name is required.");
            await using var db = Open();
            await db.OpenAsync(ct);
            await using var tx = await db.BeginTransactionAsync(ct);
            var now = AppClock.UtcNow.ToString("yyyy-MM-dd HH:mm:ss",
                CultureInfo.InvariantCulture);
            await using (var del = Cmd(db, tx, """
                DELETE FROM report_analysis_views
                WHERE company_id = @company AND report_key = @report
                  AND owner_user = @user AND view_name = @name
                """,
                ("@company", companyId), ("@report", reportKey),
                ("@user", userName), ("@name", name.Trim())))
                await del.ExecuteNonQueryAsync(ct);
            await using (var ins = Cmd(db, tx, """
                INSERT INTO report_analysis_views
                    (id, company_id, report_key, view_name, owner_user,
                     is_shared, spec_json, created_at, updated_at, updated_by)
                VALUES (@id, @company, @report, @name, @user,
                        @shared, @spec, @now, @now, @user)
                """,
                ("@id", Guid.NewGuid().ToString("N")),
                ("@company", companyId), ("@report", reportKey),
                ("@name", name.Trim()), ("@user", userName),
                ("@shared", IsPg ? shared : shared ? 1 : 0),
                ("@spec", spec.ToJson()), ("@now", now)))
                await ins.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
            await AppHost.Audit.LogUserActionAsync(userName,
                "ReportAnalysisViewSaved", $"{reportKey} | {name.Trim()}");
        }

        /// <summary>Deletes one of the owner's own views; a shared
        /// view owned by someone else is never deleted here.</summary>
        public static async Task<bool> DeleteAsync(
            string companyId, string reportKey, string userName, string id,
            CancellationToken ct = default)
        {
            await using var db = Open();
            await db.OpenAsync(ct);
            await using var tx = await db.BeginTransactionAsync(ct);
            int affected;
            await using (var cmd = Cmd(db, tx, """
                DELETE FROM report_analysis_views
                WHERE id = @id AND company_id = @company
                  AND report_key = @report AND owner_user = @user
                """,
                ("@id", id), ("@company", companyId),
                ("@report", reportKey), ("@user", userName)))
                affected = await cmd.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
            if (affected > 0)
                await AppHost.Audit.LogUserActionAsync(userName,
                    "ReportAnalysisViewDeleted", $"{reportKey} | {id}");
            return affected > 0;
        }
    }
}
