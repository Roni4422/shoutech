using Xunit;

// The integration suite shares process-wide AppState, AppHost permissions,
// and connection settings. Running these fixtures concurrently lets one test
// replace another test's active company/database and also prevents safe SQLite
// cleanup. Keep the suite deterministic until those globals are isolated.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

#if SHOUTECH_DATABASE_ONLY
namespace ShouTech.App.Services
{
    // DatabaseOnly test build (issue 37): SchMig.cs is linked in so
    // DefSvT can migrate a real SQLite database on Linux, but the
    // WPF AppHost is not. This stub provides the one member SchMig
    // uses; migration failures still surface as test failures via
    // SchemaMigrator's result, never silently.
    internal static class AppHost
    {
        internal static class Errors
        {
            internal static void Report(
                string code,
                System.Exception? exception = null,
                string? context = null,
                [System.Runtime.CompilerServices.CallerFilePath] string sourceFile = "",
                [System.Runtime.CompilerServices.CallerMemberName] string sourceMember = "",
                [System.Runtime.CompilerServices.CallerLineNumber] int sourceLine = 0)
                => System.Console.Error.WriteLine(
                    $"[{code}] {context}: {exception?.Message}");
        }
    }

    // Same semantics as the WPF DatabaseRuntime/SqlIdentifier
    // helpers SchMig calls (foreign keys on, validated quoting).
    internal static class DatabaseRuntime
    {
        internal static string NormalizeSqliteConnectionString(string value)
        {
            var builder = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(value.Trim());
            builder.ForeignKeys = true;
            if (builder.DataSource != ":memory:"
                && !builder.DataSource.StartsWith("file:", System.StringComparison.OrdinalIgnoreCase))
                builder.DataSource = System.IO.Path.GetFullPath(builder.DataSource);
            return builder.ToString();
        }
    }

    internal static class SqlIdentifier
    {
        internal static string Quote(string? identifier)
        {
            if (string.IsNullOrWhiteSpace(identifier)
                || !System.Text.RegularExpressions.Regex.IsMatch(identifier, "^[A-Za-z_][A-Za-z0-9_]*$"))
                throw new System.ArgumentException($"Unsafe SQL identifier: '{identifier}'.");
            return $"\"{identifier}\"";
        }
    }
}
#endif
