using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.Sqlite;

internal static class ScaleBench
{
    public static int ReadRowCount(string[] args)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--rows", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var rows))
                return Math.Clamp(rows, 10_000, 10_000_000);
        }

        var configured = Environment.GetEnvironmentVariable("SHOUTECH_PERF_ROWS");
        return int.TryParse(configured, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? Math.Clamp(value, 10_000, 10_000_000)
            : 100_000;
    }

    public static async Task RunAsync(string databasePath, int rows)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWrite,
            ForeignKeys = true,
            Pooling = false
        }.ToString();

        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        await using (var setup = connection.CreateCommand())
        {
            setup.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;";
            await setup.ExecuteNonQueryAsync();
        }

        await EnsurePerformanceFixtureAsync(connection);
        await SeedLedgerAsync(connection, rows);
        var count = await ScalarAsync(connection,
            "SELECT COUNT(*) FROM journal_entries WHERE company_id = 'PERF-SCALE';");
        if (count != rows)
            throw new InvalidOperationException($"Scale fixture expected {rows} journal headers but found {count}.");

        var from = "2025-01-01";
        var to = "2026-01-01";
        var listSql = "SELECT journal_entry_id, entry_date, status FROM journal_entries " +
                      "WHERE company_id = $company ORDER BY entry_date DESC, journal_entry_id DESC LIMIT 100 OFFSET 5000;";
        var summarySql = "SELECT j.journal_entry_id, j.entry_date, COALESCE(SUM(l.debit), 0) " +
                         "FROM journal_entries j LEFT JOIN journal_entry_lines l " +
                         "ON l.journal_entry_id = j.journal_entry_id " +
                         "WHERE j.company_id = $company AND j.entry_date >= $from AND j.entry_date < $to " +
                         "GROUP BY j.journal_entry_id, j.entry_date ORDER BY j.entry_date DESC, j.journal_entry_id DESC LIMIT 100;";

        await AssertProductionIndexAsync(connection, listSql);
        await MeasureAsync(connection, "ledger-page-indexed", listSql, rows, from, to);
        await MeasureAsync(connection, "ledger-summary-indexed", summarySql, rows, from, to);
        Console.WriteLine($"PERF-SCALE rows={rows} seed=journal_entries+2_lines_per_header provider=SQLite index=ix_journal_entries_company_date");
    }

    private static async Task AssertProductionIndexAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN " + sql;
        command.Parameters.AddWithValue("$company", "PERF-SCALE");
        command.Parameters.AddWithValue("$from", "2025-01-01");
        command.Parameters.AddWithValue("$to", "2026-01-01");

        await using var reader = await command.ExecuteReaderAsync();
        var plan = new List<string>();
        while (await reader.ReadAsync())
            plan.Add(Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? string.Empty);

        var description = string.Join(" | ", plan);
        Console.WriteLine("PERF-SCALE ledger-page-query-plan " + description);
        if (!description.Contains("ix_journal_entries_company_date", StringComparison.OrdinalIgnoreCase)
            || description.Contains("USE TEMP B-TREE", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "SQLite did not use the production company/date journal index for the ledger page without an extra sort.");
    }

    private static async Task EnsurePerformanceFixtureAsync(SqliteConnection connection)
    {
        await using (var company = connection.CreateCommand())
        {
            company.CommandText = """
                INSERT INTO companies
                    (company_id, company_code, company_name, company_name_en, currency_code, language_code)
                VALUES ('PERF-SCALE', 'PERF-SCALE', 'Performance Fixture', 'Performance Fixture', 'USD', 'en');
                """;
            await company.ExecuteNonQueryAsync();
        }

        await using (var account = connection.CreateCommand())
        {
            account.CommandText = """
                INSERT INTO chart_of_accounts
                    (account_id, company_id, account_code, account_name, account_type,
                     is_postable, is_active, is_deleted)
                VALUES ('PERF-ACCOUNT', 'PERF-SCALE', '1000', 'Performance Account', 'ASSET', 1, 1, 0);
                """;
            await account.ExecuteNonQueryAsync();
        }

        for (var year = 2022; year <= 2026; year++)
        {
            await using var fiscalYear = connection.CreateCommand();
            fiscalYear.CommandText = """
                INSERT INTO fiscal_years
                    (company_id, fiscal_year, database_name, start_date, end_date, is_current, is_closed)
                VALUES ('PERF-SCALE', $year, '', $start, $end, 0, 0);
                """;
            fiscalYear.Parameters.AddWithValue("$year", year);
            fiscalYear.Parameters.AddWithValue("$start", $"{year:D4}-01-01");
            fiscalYear.Parameters.AddWithValue("$end", $"{year:D4}-12-31");
            await fiscalYear.ExecuteNonQueryAsync();

            await using var getYearId = connection.CreateCommand();
            getYearId.CommandText = "SELECT fiscal_year_id FROM fiscal_years WHERE company_id='PERF-SCALE' AND fiscal_year=$year;";
            getYearId.Parameters.AddWithValue("$year", year);
            var yearId = Convert.ToInt64(await getYearId.ExecuteScalarAsync(), CultureInfo.InvariantCulture);

            for (var month = 1; month <= 12; month++)
            {
                var start = new DateOnly(year, month, 1);
                var end = start.AddMonths(1).AddDays(-1);
                await using var period = connection.CreateCommand();
                period.CommandText = """
                    INSERT INTO fiscal_periods
                        (fiscal_period_id, company_id, fiscal_year_id, period_number,
                         period_name, start_date, end_date, status)
                    VALUES ($id, 'PERF-SCALE', $yearId, $month, $name, $start, $end, 'OPEN');
                    """;
                period.Parameters.AddWithValue("$id", $"PERF-PERIOD-{year:D4}-{month:D2}");
                period.Parameters.AddWithValue("$yearId", yearId);
                period.Parameters.AddWithValue("$month", month);
                period.Parameters.AddWithValue("$name", $"{year:D4}-{month:D2}");
                period.Parameters.AddWithValue("$start", start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                period.Parameters.AddWithValue("$end", end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                await period.ExecuteNonQueryAsync();
            }
        }
    }

    private static async Task SeedLedgerAsync(SqliteConnection connection, int rows)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        await using var header = connection.CreateCommand();
        header.Transaction = (SqliteTransaction)transaction;
        header.CommandText =
            "INSERT INTO journal_entries " +
            "(journal_entry_id, company_id, entry_date, fiscal_period_id, description, status, created_by) " +
            "VALUES ($id, 'PERF-SCALE', $date, $period, 'Synthetic performance fixture', 0, 'PERF');";
        var headerId = header.Parameters.Add("$id", SqliteType.Text);
        var headerDate = header.Parameters.Add("$date", SqliteType.Text);
        var headerPeriod = header.Parameters.Add("$period", SqliteType.Text);
        await header.PrepareAsync();

        await using var line = connection.CreateCommand();
        line.Transaction = (SqliteTransaction)transaction;
        line.CommandText =
            "INSERT INTO journal_entry_lines " +
            "(journal_entry_id, line_number, account_id, debit, credit, note) " +
            "VALUES ($id, $line, 'PERF-ACCOUNT', $debit, $credit, 'Synthetic performance fixture');";
        var lineId = line.Parameters.Add("$id", SqliteType.Text);
        var lineNumber = line.Parameters.Add("$line", SqliteType.Integer);
        var debit = line.Parameters.Add("$debit", SqliteType.Real);
        var credit = line.Parameters.Add("$credit", SqliteType.Real);
        await line.PrepareAsync();

        await using var post = connection.CreateCommand();
        post.Transaction = (SqliteTransaction)transaction;
        post.CommandText = "UPDATE journal_entries SET status = 1 WHERE journal_entry_id = $id;";
        var postId = post.Parameters.Add("$id", SqliteType.Text);
        await post.PrepareAsync();

        var start = new DateOnly(2022, 1, 1);
        for (var i = 1; i <= rows; i++)
        {
            var id = "PERF-" + i.ToString("D10", CultureInfo.InvariantCulture);
            var date = start.AddDays(i % 1826).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            headerId.Value = id;
            headerDate.Value = date;
            headerPeriod.Value = "PERF-PERIOD-" + date[..7];
            await header.ExecuteNonQueryAsync();

            lineId.Value = id;
            lineNumber.Value = 1;
            debit.Value = 125m;
            credit.Value = 0m;
            await line.ExecuteNonQueryAsync();

            lineNumber.Value = 2;
            debit.Value = 0m;
            credit.Value = 125m;
            line.ExecuteNonQuery();

            // Respect the production posting lifecycle: insert the journal
            // as a draft, add balanced lines, then transition it to posted.
            postId.Value = id;
            post.ExecuteNonQuery();
        }

        await transaction.CommitAsync();
    }

    private static async Task MeasureAsync(
        SqliteConnection connection, string name, string sql, int rows, string from, string to)
    {
        var samples = new List<double>(7);
        for (var sample = 0; sample < 8; sample++)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("$company", "PERF-SCALE");
            command.Parameters.AddWithValue("$from", from);
            command.Parameters.AddWithValue("$to", to);

            var watch = Stopwatch.StartNew();
            await using var reader = await command.ExecuteReaderAsync();
            var returned = 0;
            while (await reader.ReadAsync())
                returned++;
            watch.Stop();

            if (sample > 0)
                samples.Add(watch.Elapsed.TotalMilliseconds);
            if (sample == 7 && returned > 100)
                throw new InvalidOperationException($"Benchmark query {name} returned an unexpected page size: {returned}.");
        }

        samples.Sort();
        var median = samples[samples.Count / 2];
        var p95 = samples[Math.Min(samples.Count - 1, (int)Math.Ceiling(samples.Count * 0.95) - 1)];
        Console.WriteLine($"PERF-SCALE {name} rows={rows} p50_ms={median:F2} p95_ms={p95:F2} samples={samples.Count}");
    }

    private static async Task<long> ScalarAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }
}
