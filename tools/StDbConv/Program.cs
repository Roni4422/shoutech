using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Infrastructure;
using System.Data.Common;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args.Any(x => x is "--help" or "-h"))
        {
            Help();
            return 0;
        }

        var copy = args.Any(x => x.Equals("--copy", StringComparison.OrdinalIgnoreCase));
        if (!copy && !args.Any(x => x.Equals("--check", StringComparison.OrdinalIgnoreCase)))
        {
            Console.Error.WriteLine("Choose --check (read-only preflight) or --copy (atomic SQLite to PostgreSQL copy).");
            Help();
            return 2;
        }

        try
        {
            var sourceProvider = DbConv.Normalize(Value(args, "--src-provider"));
            var targetProvider = DbConv.Normalize(Value(args, "--dst-provider"));
            var sourceString = Value(args, "--src");
            var targetString = Value(args, "--dst");

            await using var source = await OpenReadOnlyAsync(sourceProvider, sourceString);
            await using var target = copy
                ? await OpenTargetAsync(targetProvider, targetString)
                : await OpenReadOnlyAsync(targetProvider, targetString);
            if (copy)
            {
                if (sourceProvider != "sqlite" || targetProvider != "postgresql")
                {
                    Console.Error.WriteLine("Copy is available from SQLite to PostgreSQL only.");
                    return 2;
                }
                var copied = await DbConv.CopySqliteToPostgresAsync(source, target);
                Console.WriteLine($"Copied {copied.Rows} row(s) across {copied.Tables} table(s).");
                Console.WriteLine($"Journal debit source={copied.SourceDebit} target={copied.TargetDebit}; credit source={copied.SourceCredit} target={copied.TargetCredit}.");
                foreach (var warning in copied.Warnings) Console.WriteLine("WARNING: " + warning);
                Console.WriteLine("Conversion copy committed. Provider settings were not changed; cutover remains an operator decision.");
                return 0;
            }
            var report = await DbConv.InspectAsync(source, sourceProvider, target, targetProvider);

            Console.WriteLine($"Source: {report.SourceProvider} | migrations={report.SourceMigrationCount} | tables={report.SourceTableCount}");
            Console.WriteLine($"Source integrity: {report.SourceIntegrity}");
            Console.WriteLine($"Target: {report.TargetProvider} | migrations={report.TargetMigrationCount} | tables={report.TargetTableCount}");
            Console.WriteLine($"Target integrity: {report.TargetIntegrity}");
            foreach (var issue in report.SourceMigrationIssues) Console.Error.WriteLine("SOURCE: " + issue);
            foreach (var issue in report.TargetMigrationIssues) Console.Error.WriteLine("TARGET: " + issue);
            foreach (var issue in report.SchemaIssues) Console.Error.WriteLine("SCHEMA: " + issue);
            foreach (var item in report.Blockers) Console.Error.WriteLine("BLOCKER: " + item);
            foreach (var item in report.Warnings) Console.WriteLine("WARNING: " + item);
            Console.WriteLine(report.PreflightPassed
                ? "Structural preflight passed. No data was copied; run --copy for the atomic row copy with value validation and balance tie-out."
                : "Structural preflight failed. Resolve all blockers before conversion.");
            return report.PreflightPassed ? 0 : 4;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Preflight failed: {ex.GetType().Name}: {ex.Message}");
            return 2;
        }
    }

    private static string Value(string[] args, string key)
    {
        var i = Array.FindIndex(args, x => x.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (i < 0 || i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            throw new ArgumentException($"Missing value for {key}.");
        return args[i + 1];
    }

    private static async Task<DbConnection> OpenReadOnlyAsync(string provider, string connectionString)
    {
        if (provider == "sqlite")
        {
            var builder = new SqliteConnectionStringBuilder(connectionString)
            {
                Mode = SqliteOpenMode.ReadOnly,
                ForeignKeys = true,
                Pooling = false
            };
            var sqlite = new SqliteConnection(builder.ToString());
            await sqlite.OpenAsync();
            return sqlite;
        }

        var pg = new NpgsqlConnectionStringBuilder(connectionString)
        {
            SslMode = SslMode.Prefer,
            Pooling = false
        };
        var postgres = new NpgsqlConnection(pg.ToString());
        await postgres.OpenAsync();
        try
        {
            await using var command = postgres.CreateCommand();
            command.CommandText = "SET SESSION CHARACTERISTICS AS TRANSACTION READ ONLY;";
            await command.ExecuteNonQueryAsync();
            await using var verify = postgres.CreateCommand();
            verify.CommandText = "SHOW default_transaction_read_only;";
            var value = Convert.ToString(await verify.ExecuteScalarAsync());
            if (!string.Equals(value, "on", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("PostgreSQL did not enter read-only session mode.");
            return postgres;
        }
        catch
        {
            await postgres.DisposeAsync();
            throw;
        }
    }

    private static async Task<DbConnection> OpenTargetAsync(string provider, string connectionString)
    {
        if (provider != "postgresql")
            throw new ArgumentException("Copy target must be PostgreSQL.");
        var builder = new NpgsqlConnectionStringBuilder(connectionString)
        {
            SslMode = SslMode.Prefer,
            Pooling = false
        };
        var postgres = new NpgsqlConnection(builder.ToString());
        await postgres.OpenAsync();
        return postgres;
    }

    private static void Help()
    {
        Console.WriteLine("StDbConv - ShouTech database conversion");
        Console.WriteLine("Read-only preflight:");
        Console.WriteLine("  StDbConv --check --src-provider sqlite --src \"Data Source=company.db\"");
        Console.WriteLine("           --dst-provider postgresql --dst \"Host=server;Database=company;Username=...;Password=...\"");
        Console.WriteLine("Exit codes: 0 passed, 4 blockers, 2 invalid arguments or inspection error.");
        Console.WriteLine("Copy (atomic, after the same preflight; target business tables are replaced, its migration ledger kept):");
        Console.WriteLine("  StDbConv --copy --src-provider sqlite --src \"Data Source=company.db\"");
        Console.WriteLine("           --dst-provider postgresql --dst \"Host=server;Database=company;Username=...;Password=...\"");
        Console.WriteLine("Neither stage changes the active company provider.");
    }
}
