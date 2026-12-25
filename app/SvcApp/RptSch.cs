using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Domain;

namespace ShouTech.App.Services;

/// <summary>
/// Scheduled reports with a held outbox (migration 158), delivered
/// through messaging (migration 213): schedule -> generate -> HELD
/// outbox with preview/approve/reject -> on approve, one queued
/// email per recipient with the generated file attached (MsgSvc).
/// Approval refuses when email is not configured, so a report is
/// never marked approved-and-sent when nothing can send. The
/// scheduler runs while the app runs; missed occurrences are caught
/// up once and the rest are skipped, visibly, through the run log.
/// </summary>
public static class RptSch
{
    private static readonly char[] RecipientSeparators = { ';', ',' };
    public const int MaxFileBytes = 10 * 1024 * 1024;

    public sealed record Schedule(
        string Id, string Name, string SourceKey, string PeriodMode, string Format,
        string Recurrence, int IntervalCount, int WeekdaysMask, int MonthDay,
        string RunTime, string Status, string? NextRunAt, string? LastRunAt,
        string OwnerUser, string Recipients);

    public sealed record Run(
        string Id, string ScheduleId, string TriggerKind, string ScheduledFor,
        string StartedAt, string? FinishedAt, string Status, int RowCount, string ErrorText);

    public sealed record OutboxItem(
        string Id, string RunId, string ScheduleId, string Subject, string Status,
        string CreatedAt, string ApprovedBy, string RejectedBy, string RejectReason,
        string Files);

    private static string Company => AppState.CurrentCompanyCode ?? string.Empty;
    private static string User => AppState.CurrentUser?.Username ?? string.Empty;
    private static string NowUtc() => AppClock.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------
    // Pure recurrence / period logic (unit-tested)
    // ------------------------------------------------------------------

    /// <summary>Next local run strictly after <paramref name="afterLocal"/>.</summary>
    public static DateTime NextRun(
        string recurrence, int intervalCount, int weekdaysMask, int monthDay,
        TimeSpan runTime, DateTime afterLocal)
    {
        intervalCount = Math.Max(1, intervalCount);
        var candidate = afterLocal.Date + runTime;
        switch ((recurrence ?? string.Empty).ToUpperInvariant())
        {
            case "WEEKLY":
            {
                var mask = weekdaysMask == 0 ? 1 << (int)afterLocal.DayOfWeek : weekdaysMask;
                for (var add = 0; add < 7 * intervalCount + 7; add++)
                {
                    var day = afterLocal.Date.AddDays(add);
                    if ((mask & (1 << (int)day.DayOfWeek)) == 0) continue;
                    var when = day + runTime;
                    if (when > afterLocal) return when;
                }
                return afterLocal.Date.AddDays(7 * intervalCount) + runTime;
            }
            case "MONTHLY":
            {
                var month = new DateTime(afterLocal.Year, afterLocal.Month, 1);
                for (var add = 0; add < 24; add++)
                {
                    var target = month.AddMonths(add * intervalCount);
                    var day = Math.Min(Math.Max(1, monthDay),
                        DateTime.DaysInMonth(target.Year, target.Month));
                    var when = new DateTime(target.Year, target.Month, day) + runTime;
                    if (when > afterLocal) return when;
                }
                return month.AddMonths(intervalCount) + runTime;
            }
            default: // DAILY
                while (candidate <= afterLocal)
                    candidate = candidate.AddDays(intervalCount);
                return candidate;
        }
    }

    public static (DateTime From, DateTime To) PeriodRange(string periodMode, DateTime today)
    {
        var day = today.Date;
        return (periodMode ?? string.Empty).ToUpperInvariant() switch
        {
            "TODAY" => (day, day),
            "LAST7" => (day.AddDays(-6), day),
            "LAST30" => (day.AddDays(-29), day),
            "YTD" => (new DateTime(day.Year, 1, 1), day),
            "LASTMONTH" => (new DateTime(day.Year, day.Month, 1).AddMonths(-1),
                new DateTime(day.Year, day.Month, 1).AddDays(-1)),
            _ => (new DateTime(day.Year, day.Month, 1), day) // MTD
        };
    }

    public static bool IsValidRecipient(string address)
        => !string.IsNullOrWhiteSpace(address) &&
           Regex.IsMatch(address.Trim(), @"^[^@\s]+@[^@\s]+\.[^@\s]+$");

    // ------------------------------------------------------------------
    // Database helpers
    // ------------------------------------------------------------------

    private static DbConnection Open()
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            throw new AppError(ErrorCodes.DatabaseConnectionFailed,
                "No company database is open.");
        DbConnection connection = DatabaseRuntime.IsPostgreSql()
            ? new ShouTech.Infrastructure.GuardedPgConnection(cs)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(cs));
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

    private static async Task<List<Dictionary<string, object?>>> QueryAsync(
        string sql, CancellationToken ct, params (string, object?)[] parameters)
    {
        await using var connection = Open();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters) Add(command, name, value);
        var rows = new List<Dictionary<string, object?>>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < reader.FieldCount; i++)
                row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            rows.Add(row);
        }
        return rows;
    }

    private static async Task<int> ExecuteAsync(
        string sql, CancellationToken ct, params (string, object?)[] parameters)
    {
        await using var connection = Open();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters) Add(command, name, value);
        return await command.ExecuteNonQueryAsync(ct);
    }

    private static string S(Dictionary<string, object?> row, string key)
        => row.TryGetValue(key, out var value) && value is not null
            ? Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty
            : string.Empty;

    private static int I(Dictionary<string, object?> row, string key)
        => row.TryGetValue(key, out var value) && value is not null
            ? Convert.ToInt32(value, CultureInfo.InvariantCulture) : 0;

    private static void Require(string permission)
    {
        if (!AppHost.Permissions.Has(permission))
            throw new AppError(ErrorCodes.PermissionDenied,
                $"Missing permission: {permission}.");
    }

    // ------------------------------------------------------------------
    // Schedules CRUD
    // ------------------------------------------------------------------

    public static async Task<IReadOnlyList<Schedule>> ListSchedulesAsync(CancellationToken ct = default)
    {
        Require(PermCat.Reporting.ScheduleView);
        var recipientsSql = DatabaseRuntime.IsPostgreSql()
            ? "COALESCE((SELECT string_agg(r.address, '; ') FROM report_schedule_recipients r WHERE r.schedule_id = s.id), '')"
            : "''";
        var rows = await QueryAsync($"""
            SELECT s.*, {recipientsSql} AS recipients
            FROM report_schedules s
            WHERE s.company_id = $company AND CAST(s.is_deleted AS TEXT) IN ('0', 'false')
            ORDER BY s.name;
            """, ct, ("$company", Company));
        // SQLite has no string_agg; fall back per schedule when needed.
        var schedules = new List<Schedule>();
        foreach (var row in rows)
        {
            var recipients = S(row, "recipients");
            if (recipients.Length == 0 && !DatabaseRuntime.IsPostgreSql())
            {
                var found = await QueryAsync(
                    "SELECT address FROM report_schedule_recipients WHERE schedule_id = $id ORDER BY address;",
                    ct, ("$id", S(row, "id")));
                recipients = string.Join("; ", found.Select(r => S(r, "address")));
            }
            schedules.Add(new Schedule(
                S(row, "id"), S(row, "name"), S(row, "source_key"), S(row, "period_mode"),
                S(row, "format"), S(row, "recurrence"), I(row, "interval_count"),
                I(row, "weekdays_mask"), I(row, "month_day"), S(row, "run_time"),
                S(row, "status"),
                row.TryGetValue("next_run_at", out var next) ? next?.ToString() : null,
                row.TryGetValue("last_run_at", out var last) ? last?.ToString() : null,
                S(row, "owner_user"), recipients));
        }
        return schedules;
    }

    public static async Task<string> SaveScheduleAsync(
        string? id, string name, string sourceKey, string periodMode, string format,
        string recurrence, int intervalCount, int weekdaysMask, int monthDay,
        string runTime, string status, string recipients, CancellationToken ct = default)
    {
        Require(PermCat.Reporting.ScheduleManage);
        if (string.IsNullOrWhiteSpace(name))
            throw new AppError(ErrorCodes.WindowOperationFailed, "A schedule name is required.");
        if (!RptRun.IsSource(sourceKey))
            throw new AppError(ErrorCodes.WindowOperationFailed,
                $"Unknown report source '{sourceKey}'.");
        if (!TimeSpan.TryParseExact(runTime?.Trim(), @"hh\:mm",
                CultureInfo.InvariantCulture, out var parsedTime))
            throw new AppError(ErrorCodes.WindowOperationFailed,
                "Run time must be HH:mm.");
        format = (format ?? "PDF").ToUpperInvariant();
        if (format is not ("PDF" or "XLSX" or "BOTH"))
            throw new AppError(ErrorCodes.WindowOperationFailed, "Format must be PDF, XLSX, or BOTH.");
        recurrence = (recurrence ?? "DAILY").ToUpperInvariant();
        if (recurrence is not ("DAILY" or "WEEKLY" or "MONTHLY"))
            throw new AppError(ErrorCodes.WindowOperationFailed, "Recurrence must be daily, weekly, or monthly.");
        periodMode = (periodMode ?? "MTD").ToUpperInvariant();
        if (periodMode is not ("TODAY" or "LAST7" or "LAST30" or "MTD" or "YTD" or "LASTMONTH"))
            throw new AppError(ErrorCodes.WindowOperationFailed,
                "Period must be TODAY, LAST7, LAST30, MTD, YTD, or LASTMONTH.");
        status = (status ?? "ACTIVE").ToUpperInvariant();
        if (status is not ("ACTIVE" or "PAUSED"))
            throw new AppError(ErrorCodes.WindowOperationFailed, "Status must be ACTIVE or PAUSED.");

        var addresses = (recipients ?? string.Empty)
            .Split(RecipientSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var invalid = addresses.FirstOrDefault(a => !IsValidRecipient(a));
        if (invalid is not null)
            throw new AppError(ErrorCodes.WindowOperationFailed,
                $"Recipient '{invalid}' is not a valid email address.");

        var scheduleId = string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N") : id;
        var nextLocal = NextRun(recurrence, intervalCount, weekdaysMask, monthDay,
            parsedTime, AppClock.LocalNow);
        var nextUtc = status == "ACTIVE"
            ? nextLocal.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)
            : null;
        var now = NowUtc();

        await using var connection = Open();
        await using var transaction = await connection.BeginTransactionAsync(ct);
        async Task<int> Exec(string sql, params (string, object?)[] parameters)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            foreach (var (n, v) in parameters) Add(command, n, v);
            return await command.ExecuteNonQueryAsync(ct);
        }

        if (string.IsNullOrWhiteSpace(id))
        {
            await Exec("""
                INSERT INTO report_schedules
                    (id, company_id, name, source_key, period_mode, format, recurrence,
                     interval_count, weekdays_mask, month_day, run_time, status,
                     next_run_at, owner_user, created_at, updated_at, updated_by)
                VALUES ($id,$company,$name,$source,$period,$format,$recurrence,
                        $interval,$mask,$monthDay,$runTime,$status,$next,$owner,$now,$now,$user);
                """,
                ("$id", scheduleId), ("$company", Company), ("$name", name.Trim()),
                ("$source", sourceKey), ("$period", periodMode),
                ("$format", format), ("$recurrence", recurrence),
                ("$interval", Math.Max(1, intervalCount)), ("$mask", weekdaysMask),
                ("$monthDay", Math.Clamp(monthDay, 1, 31)), ("$runTime", runTime!.Trim()),
                ("$status", status), ("$next", nextUtc), ("$owner", User),
                ("$now", now), ("$user", User));
        }
        else
        {
            var updated = await Exec("""
                UPDATE report_schedules SET name=$name, source_key=$source,
                    period_mode=$period, format=$format, recurrence=$recurrence,
                    interval_count=$interval, weekdays_mask=$mask, month_day=$monthDay,
                    run_time=$runTime, status=$status, next_run_at=$next,
                    updated_at=$now, updated_by=$user
                WHERE id=$id AND company_id=$company;
                """,
                ("$id", scheduleId), ("$company", Company), ("$name", name.Trim()),
                ("$source", sourceKey), ("$period", periodMode),
                ("$format", format), ("$recurrence", recurrence),
                ("$interval", Math.Max(1, intervalCount)), ("$mask", weekdaysMask),
                ("$monthDay", Math.Clamp(monthDay, 1, 31)), ("$runTime", runTime!.Trim()),
                ("$status", status), ("$next", nextUtc), ("$now", now), ("$user", User));
            if (updated != 1)
                throw new AppError(ErrorCodes.WindowOperationFailed,
                    "Schedule not found in the current company; nothing was saved.");
        }

        await Exec("DELETE FROM report_schedule_recipients WHERE schedule_id = $id;",
            ("$id", scheduleId));
        foreach (var address in addresses)
            await Exec("""
                INSERT INTO report_schedule_recipients (id, schedule_id, address, display_name)
                VALUES ($id, $schedule, $address, '');
                """, ("$id", Guid.NewGuid().ToString("N")),
                ("$schedule", scheduleId), ("$address", address));
        await transaction.CommitAsync(ct);
        return scheduleId;
    }

    public static async Task DeleteScheduleAsync(string id, CancellationToken ct = default)
    {
        Require(PermCat.Reporting.ScheduleManage);
        var deleted = DatabaseRuntime.IsPostgreSql() ? (object)true : 1;
        var rows = await ExecuteAsync(
            "UPDATE report_schedules SET is_deleted = $deleted, status = 'PAUSED', next_run_at = NULL, updated_at = $now, updated_by = $user WHERE id = $id AND company_id = $company;",
            ct, ("$deleted", deleted), ("$now", NowUtc()), ("$user", User),
            ("$id", id), ("$company", Company));
        if (rows != 1)
            throw new AppError(ErrorCodes.WindowOperationFailed,
                "Schedule not found in the current company.");
    }

    public static async Task<IReadOnlyList<Run>> ListRunsAsync(CancellationToken ct = default)
    {
        Require(PermCat.Reporting.ScheduleView);
        var rows = await QueryAsync("""
            SELECT * FROM report_runs WHERE company_id = $company
            ORDER BY started_at DESC LIMIT 200;
            """, ct, ("$company", Company));
        return rows.Select(r => new Run(
            S(r, "id"), S(r, "schedule_id"), S(r, "trigger_kind"), S(r, "scheduled_for"),
            S(r, "started_at"),
            r.TryGetValue("finished_at", out var finished) ? finished?.ToString() : null,
            S(r, "status"), I(r, "row_count"), S(r, "error_text"))).ToList();
    }

    public static async Task<IReadOnlyList<OutboxItem>> ListOutboxAsync(CancellationToken ct = default)
    {
        Require(PermCat.Reporting.OutboxView);
        var rows = await QueryAsync("""
            SELECT o.* FROM report_outbox o WHERE o.company_id = $company
            ORDER BY o.created_at DESC LIMIT 200;
            """, ct, ("$company", Company));
        var items = new List<OutboxItem>();
        foreach (var row in rows)
        {
            var files = await QueryAsync(
                "SELECT file_name, format, size_bytes FROM report_outbox_files WHERE outbox_id = $id ORDER BY format;",
                ct, ("$id", S(row, "id")));
            items.Add(new OutboxItem(
                S(row, "id"), S(row, "run_id"), S(row, "schedule_id"), S(row, "subject"),
                S(row, "status"), S(row, "created_at"), S(row, "approved_by"),
                S(row, "rejected_by"), S(row, "reject_reason"),
                string.Join("; ", files.Select(f =>
                    $"{S(f, "file_name")} ({I(f, "size_bytes")} bytes)"))));
        }
        return items;
    }

    public static async Task<(string FileName, byte[] Content)?> FirstOutboxFileAsync(
        string outboxId, CancellationToken ct = default)
    {
        Require(PermCat.Reporting.OutboxView);
        var rows = await QueryAsync("""
            SELECT f.file_name, f.content FROM report_outbox_files f
            INNER JOIN report_outbox o ON o.id = f.outbox_id
            WHERE f.outbox_id = $id AND o.company_id = $company
            ORDER BY f.format LIMIT 1;
            """, ct, ("$id", outboxId), ("$company", Company));
        if (rows.Count == 0) return null;
        var content = rows[0].TryGetValue("content", out var value) && value is byte[] bytes
            ? bytes : Array.Empty<byte>();
        return (S(rows[0], "file_name"), content);
    }

    public static async Task ApproveOutboxAsync(string id, CancellationToken ct = default)
    {
        Require(PermCat.Reporting.OutboxApprove);
        var items = await QueryAsync("""
            SELECT o.subject, o.schedule_id FROM report_outbox o
            WHERE o.id = $id AND o.company_id = $company AND o.status = 'HELD';
            """, ct, ("$id", id), ("$company", Company));
        if (items.Count != 1)
            throw new AppError(ErrorCodes.WindowOperationFailed,
                "Only a HELD outbox item in the current company can be approved.");
        var recipients = await QueryAsync(
            "SELECT address FROM report_schedule_recipients WHERE schedule_id = $id ORDER BY address;",
            ct, ("$id", S(items[0], "schedule_id")));
        var file = await FirstOutboxFileAsync(id, ct);
        // Queue delivery first (deduped per outbox item + recipient):
        // an unconfigured mail provider refuses here and the item
        // stays HELD instead of faking a send.
        await MsgSvc.QueueReportDeliveryAsync(
            S(items[0], "subject"),
            recipients.Select(r => S(r, "address")).ToList(),
            file?.FileName, file?.Content, id, ct);
        var rows = await ExecuteAsync("""
            UPDATE report_outbox SET status = 'APPROVED', approved_by = $user, approved_at = $now
            WHERE id = $id AND company_id = $company AND status = 'HELD';
            """, ct, ("$user", User), ("$now", NowUtc()), ("$id", id), ("$company", Company));
        if (rows != 1)
            throw new AppError(ErrorCodes.WindowOperationFailed,
                "Only a HELD outbox item in the current company can be approved.");
    }

    public static async Task RejectOutboxAsync(string id, string reason, CancellationToken ct = default)
    {
        Require(PermCat.Reporting.OutboxApprove);
        if (string.IsNullOrWhiteSpace(reason))
            throw new AppError(ErrorCodes.WindowOperationFailed,
                "A rejection reason is required.");
        var rows = await ExecuteAsync("""
            UPDATE report_outbox SET status = 'REJECTED', rejected_by = $user,
                rejected_at = $now, reject_reason = $reason
            WHERE id = $id AND company_id = $company AND status = 'HELD';
            """, ct, ("$user", User), ("$now", NowUtc()), ("$reason", reason.Trim()),
            ("$id", id), ("$company", Company));
        if (rows != 1)
            throw new AppError(ErrorCodes.WindowOperationFailed,
                "Only a HELD outbox item in the current company can be rejected.");
    }

    public static async Task<int> HeldOutboxCountAsync(CancellationToken ct = default)
    {
        var rows = await QueryAsync(
            "SELECT COUNT(*) AS c FROM report_outbox WHERE company_id = $company AND status = 'HELD';",
            ct, ("$company", Company));
        return rows.Count > 0 ? I(rows[0], "c") : 0;
    }

    // ------------------------------------------------------------------
    // Generation: schedule -> run -> HELD outbox (never external)
    // ------------------------------------------------------------------

    public static async Task<Run> RunScheduleAsync(
        string scheduleId, string triggerKind, string? scheduledForUtc = null,
        CancellationToken ct = default)
    {
        if (triggerKind == "MANUAL") Require(PermCat.Reporting.ScheduleRun);
        var schedules = await QueryAsync("""
            SELECT * FROM report_schedules
            WHERE id = $id AND company_id = $company
              AND CAST(is_deleted AS TEXT) IN ('0', 'false');
            """, ct, ("$id", scheduleId), ("$company", Company));
        if (schedules.Count == 0)
            throw new AppError(ErrorCodes.WindowOperationFailed, "Schedule not found.");
        var schedule = schedules[0];
        var scheduledFor = scheduledForUtc ?? NowUtc();
        var runId = Guid.NewGuid().ToString("N");
        var idempotency = $"{scheduleId}:{scheduledFor}:{triggerKind}";

        try
        {
            await ExecuteAsync("""
                INSERT INTO report_runs
                    (id, schedule_id, company_id, trigger_kind, scheduled_for,
                     started_at, status, idempotency_key)
                VALUES ($id,$schedule,$company,$trigger,$scheduled,$now,'RUNNING',$key);
                """, ct, ("$id", runId), ("$schedule", scheduleId), ("$company", Company),
                ("$trigger", triggerKind), ("$scheduled", scheduledFor),
                ("$now", NowUtc()), ("$key", idempotency));
        }
        catch (Exception ex) when (ex is SqliteException or PostgresException)
        {
            AppHost.Errors.Report(ErrorCodes.DatabaseQueryFailed, ex, "RptSch.RunSchedule.Claim");
            throw new AppError(ErrorCodes.WindowOperationFailed,
                "This schedule occurrence has already been claimed.");
        }

        try
        {
            var (from, to) = PeriodRange(S(schedule, "period_mode"), AppClock.Today);
            var rows = await RptRun.ExecuteAsync(S(schedule, "source_key"), from, to, ct)
                ?? throw new AppError(ErrorCodes.WindowOperationFailed,
                    $"Report source '{S(schedule, "source_key")}' is not runnable.");
            var rtl = string.Equals(UsrPrefLoadLang(), "ar", StringComparison.OrdinalIgnoreCase);
            var model = RptRun.BuildModel(
                S(schedule, "source_key"), S(schedule, "name"),
                AppState.CurrentCompanyDisplayName, User,
                $"{from:yyyy-MM-dd} - {to:yyyy-MM-dd}", rows, rtl,
                key => AppHost.Localization.GetString(key) ?? key);

            var files = new List<(string Name, string Format, byte[] Content)>();
            var format = S(schedule, "format").ToUpperInvariant();
            if (format is "PDF" or "BOTH")
                files.Add(($"{S(schedule, "source_key")}.pdf", "PDF", XptServ.RenderPdfBytes(model)));
            if (format is "XLSX" or "BOTH")
                files.Add(($"{S(schedule, "source_key")}.xlsx", "XLSX", XptServ.RenderExcelBytes(model)));
            foreach (var file in files)
            {
                if (file.Content.Length > MaxFileBytes)
                    throw new AppError(ErrorCodes.WindowOperationFailed,
                        $"Generated {file.Format} file exceeds the {MaxFileBytes / (1024 * 1024)} MB outbox limit.");
            }

            var outboxId = Guid.NewGuid().ToString("N");
            await using var connection = Open();
            await using var transaction = await connection.BeginTransactionAsync(ct);
            async Task Exec(string sql, params (string, object?)[] parameters)
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = sql;
                foreach (var (n, v) in parameters) Add(command, n, v);
                await command.ExecuteNonQueryAsync(ct);
            }

            await Exec("""
                INSERT INTO report_outbox
                    (id, run_id, schedule_id, company_id, subject, body_text, status, created_at)
                VALUES ($id,$run,$schedule,$company,$subject,$body,'HELD',$now);
                """, ("$id", outboxId), ("$run", runId), ("$schedule", scheduleId),
                ("$company", Company), ("$subject", S(schedule, "name")),
                ("$body", $"{S(schedule, "source_key")} {from:yyyy-MM-dd} - {to:yyyy-MM-dd}; held for approval. Nothing has been sent."),
                ("$now", NowUtc()));
            foreach (var file in files)
            {
                await Exec("""
                    INSERT INTO report_outbox_files
                        (id, outbox_id, file_name, format, size_bytes, sha256, content)
                    VALUES ($id,$outbox,$name,$format,$size,$hash,$content);
                    """, ("$id", Guid.NewGuid().ToString("N")), ("$outbox", outboxId),
                    ("$name", file.Name), ("$format", file.Format),
                    ("$size", file.Content.Length),
                    ("$hash", Convert.ToHexString(SHA256.HashData(file.Content))),
                    ("$content", file.Content));
            }
            await Exec("""
                UPDATE report_runs SET status = 'SUCCEEDED', finished_at = $now,
                    row_count = $rows WHERE id = $id;
                """, ("$now", NowUtc()), ("$rows", rows.Count), ("$id", runId));

            var nextUtc = NextAfterRun(schedule);
            await Exec("""
                UPDATE report_schedules SET last_run_at = $now, next_run_at = $next,
                    updated_at = $now WHERE id = $id AND company_id = $company;
                """, ("$now", NowUtc()), ("$next", nextUtc),
                ("$id", scheduleId), ("$company", Company));
            await transaction.CommitAsync(ct);

            return new Run(runId, scheduleId, triggerKind, scheduledFor,
                NowUtc(), NowUtc(), "SUCCEEDED", rows.Count, string.Empty);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "RptSch.RunSchedule");
            try
            {
                await ExecuteAsync("""
                    UPDATE report_runs SET status = 'FAILED', finished_at = $now,
                        error_text = $error WHERE id = $id;
                    """, CancellationToken.None,
                    ("$now", NowUtc()), ("$error", ex.Message), ("$id", runId));
            }
            catch (Exception recordEx)
            {
                AppHost.Errors.Report(ErrorCodes.DatabaseQueryFailed, recordEx, "RptSch.RunSchedule.RecordFailure");
            }
            throw;
        }
    }

    private static string UsrPrefLoadLang()
    {
        try { return Configuration.UsrPref.Load().Lang; }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.SettingsLoadFailed, ex, "RptSch.Lang");
            return "en";
        }
    }

    private static string? NextAfterRun(Dictionary<string, object?> schedule)
    {
        if (!string.Equals(S(schedule, "status"), "ACTIVE", StringComparison.OrdinalIgnoreCase))
            return null;
        if (!TimeSpan.TryParseExact(S(schedule, "run_time"), @"hh\:mm",
                CultureInfo.InvariantCulture, out var runTime))
            runTime = new TimeSpan(8, 0, 0);
        var next = NextRun(S(schedule, "recurrence"), I(schedule, "interval_count"),
            I(schedule, "weekdays_mask"), I(schedule, "month_day"), runTime, AppClock.LocalNow);
        return next.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
    }

    // ------------------------------------------------------------------
    // In-app scheduler loop (runs while the app runs)
    // ------------------------------------------------------------------

    private static CancellationTokenSource? _loopCts;
    private static readonly SemaphoreSlim LoopGate = new(1, 1);

    public static void StartLoop()
    {
        if (_loopCts is not null) return;
        _loopCts = new CancellationTokenSource();
        var token = _loopCts.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await RunDueAsync(token);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "RptSch.Loop");
                }
                try { await Task.Delay(TimeSpan.FromMinutes(1), token); }
                catch (OperationCanceledException) { break; }
            }
        }, token);
    }

    public static async Task RunDueAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(Company)) return;
        if (!await LoopGate.WaitAsync(0, ct)) return;
        try
        {
            var due = await QueryAsync("""
                SELECT id, next_run_at FROM report_schedules
                WHERE company_id = $company AND status = 'ACTIVE'
                  AND CAST(is_deleted AS TEXT) IN ('0', 'false')
                  AND next_run_at IS NOT NULL AND next_run_at <= $now
                ORDER BY next_run_at;
                """, ct, ("$company", Company), ("$now", NowUtc()));
            foreach (var row in due)
            {
                // One catch-up run per schedule; NextAfterRun then jumps
                // past every missed occurrence instead of replaying them.
                // A failing schedule must not starve the others.
                try
                {
                    await RunScheduleAsync(S(row, "id"), "CATCHUP", S(row, "next_run_at"), ct);
                }
                catch (Exception ex)
                {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "RptSch.RunDue.Schedule");
                }
            }
        }
        finally
        {
            LoopGate.Release();
        }
    }

    // ------------------------------------------------------------------
    // Role Center profile assignment
    // ------------------------------------------------------------------

    public static async Task<string> CurrentProfileAsync(CancellationToken ct = default)
    {
        var rows = await QueryAsync("""
            SELECT profile_code FROM user_role_center
            WHERE user_name = $user AND company_id = $company;
            """, ct, ("$user", User), ("$company", Company));
        return rows.Count > 0 ? S(rows[0], "profile_code") : "RC_ACCOUNTANT";
    }

    public static async Task SetProfileAsync(
        string userName, string profileCode, CancellationToken ct = default)
    {
        if (!string.Equals(userName, User, StringComparison.OrdinalIgnoreCase))
            Require(PermCat.Reporting.RoleCenterManage);
        else
            Require(PermCat.Reporting.RoleCenterView);
        var profiles = await QueryAsync(
            "SELECT profile_code FROM role_center_profiles WHERE profile_code = $code AND CAST(is_active AS TEXT) IN ('1', 'true');",
            ct, ("$code", profileCode));
        if (profiles.Count == 0)
            throw new AppError(ErrorCodes.WindowOperationFailed,
                $"Unknown role center profile '{profileCode}'.");
        await ExecuteAsync("""
            INSERT INTO user_role_center (user_name, company_id, profile_code, updated_at, updated_by)
            VALUES ($user, $company, $profile, $now, $by)
            ON CONFLICT(user_name, company_id) DO UPDATE SET
                profile_code = excluded.profile_code,
                updated_at = excluded.updated_at,
                updated_by = excluded.updated_by;
            """, ct, ("$user", userName), ("$company", Company),
            ("$profile", profileCode), ("$now", NowUtc()), ("$by", User));
    }
}
