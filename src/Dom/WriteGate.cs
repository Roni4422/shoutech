using System.Text.RegularExpressions;

namespace ShouTech.Domain;

/// <summary>
/// Central license write gate (shared-critical slice E, 2026-12-23).
///
/// The read-only promise (expired / unlicensed / viewer / demo:
/// create, edit, delete and post are refused while viewing,
/// printing, exporting and backing up existing data stay open) was
/// previously enforced only where a service remembered to call
/// EnsureCanWrite (~22 call sites, none in Views), so card and
/// window saves that write through repositories bypassed it.
///
/// Enforcement now sits at the ADO.NET layer: the guarded
/// connection/command types in Infrastructure (aliased over
/// SqliteConnection / SqliteCommand / NpgsqlConnection in the app
/// and Infra projects) call <see cref="EnsureSql"/> before every
/// execute, and explicit service entries in the few files that use
/// provider-concrete commands call <see cref="EnsureWrite"/>.
/// This class is the single decision point both paths share.
///
/// The desktop host registers the entitlement check once at
/// startup (AppHost.Initialize). With no hook registered
/// (headless tools, tests, migrator) writes are allowed: there is
/// no license context to enforce, and those hosts never open a
/// customer company interactively.
///
/// Allowlist (writes that stay legal in read-only, each with its
/// reason): audit/security trails, schema-migration bookkeeping,
/// trial/license state, telemetry/POS-sync queue bookkeeping,
/// document-number sequences (a burned number is harmless),
/// print preferences, and the login bookkeeping columns on
/// <c>users</c> (failed-login counter / lockout). Startup,
/// migration and seed code runs inside <see cref="SystemScope"/>
/// instead of widening this list.
/// </summary>
public static partial class WriteGate
{
    private static Action<string?>? _ensure;
    private static Func<bool>? _canWrite;

    private static readonly AsyncLocal<int> SystemDepth = new();

    /// <summary>Registers the host entitlement check. The delegate
    /// receives a module key (POS/HR/MFG/CRM) when the write target
    /// identifies one, otherwise null, and throws a cataloged
    /// <see cref="AppError"/> when the write is refused.</summary>
    public static void Register(Action<string?> ensure, Func<bool> canWrite)
    {
        _ensure = ensure ?? throw new ArgumentNullException(nameof(ensure));
        _canWrite = canWrite ?? throw new ArgumentNullException(nameof(canWrite));
    }

    /// <summary>True when business writes are currently allowed
    /// (no hook registered, or the host license grants writes).</summary>
    public static bool CanWrite => _canWrite?.Invoke() ?? true;

    /// <summary>Refuses a business write in read-only / unlicensed
    /// module state. No-op inside <see cref="SystemScope"/>.</summary>
    public static void EnsureWrite(string? moduleKey = null)
    {
        if (SystemDepth.Value > 0)
            return;
        _ensure?.Invoke(moduleKey);
    }

    /// <summary>Export/backup-create of existing data is allowed in
    /// every license state; this documents the call site intent
    /// and grants nothing else (restore/import stay write-gated
    /// because they execute INSERT/UPDATE/DELETE).</summary>
    public static void EnsureCanExportExistingData()
    {
    }

    /// <summary>
    /// Ambient scope for startup / migration / seed / company
    /// provisioning writes that must run before (or regardless of)
    /// license state so an existing company can always open
    /// read-only. Nesting-safe and async-flowing. Every use site
    /// must state its reason; this is not a general bypass.
    /// </summary>
    public static IDisposable SystemScope(string reason)
    {
        _ = reason;
        SystemDepth.Value++;
        return new Scope();
    }

    private sealed class Scope : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            if (SystemDepth.Value > 0)
                SystemDepth.Value--;
        }
    }

    /// <summary>
    /// Classifies one command text and refuses it when it writes
    /// business data in read-only state. Reads (SELECT/PRAGMA/
    /// EXPLAIN/SHOW), allowlisted system writes, and anything
    /// inside <see cref="SystemScope"/> pass.
    /// </summary>
    public static void EnsureSql(string? commandText)
    {
        if (SystemDepth.Value > 0 || _ensure is null || string.IsNullOrWhiteSpace(commandText))
            return;

        foreach (var statement in SplitStatements(commandText))
        {
            var write = Classify(statement);
            if (write is null)
                continue;
            if (IsAllowlisted(write.Value, statement))
                continue;
            _ensure(ModuleForTable(write.Value.Table));
            // One refusal throws; reaching here means this write is
            // licensed. Later statements in the batch still need
            // their own module check (e.g. core + POS tables).
        }
    }

    private readonly record struct Write(string Verb, string? Table);

    // Tables whose writes are system bookkeeping, never business
    // data creation. See class summary for the reason per group.
    private static readonly HashSet<string> AllowlistedTables = new(StringComparer.OrdinalIgnoreCase)
    {
        // Audit / security trails: recording that something was
        // viewed or refused must work in read-only.
        "security_audit_log", "deletion_audit_log", "audit_chain_head",
        "journal_audit_events", "payment_allocation_reversal_audit",
        "ai_assistant_audit",
        // Migration + license/trial state: opening an existing
        // company and activating/renewing must always work.
        "schema_migrations", "trial_state",
        // Telemetry / POS-sync queue bookkeeping (draining or
        // dead-lettering already-queued messages).
        "outbound_messages",
        // Document numbering: allocating a number creates no
        // business record; a refused save may burn one.
        "document_number_sequences", "fiscal_period_number_sequences",
        "item_group_sequences",
        // Personal print preferences, needed to print existing data.
        "print_settings",
        // User preferences (language/theme/geometry/report options):
        // personal state, must save before/without a license and in
        // view-only; never business data.
        "user_preferences",
    };

    // Login bookkeeping columns on users (counter + lockout).
    // Any other users write (create/edit/disable/password) is a
    // business write and stays refused in read-only.
    private static readonly HashSet<string> LoginColumns = new(StringComparer.OrdinalIgnoreCase)
    {
        "failed_login_count", "locked_until", "last_login_at", "last_login",
    };

    private static bool IsAllowlisted(Write write, string statement)
    {
        if (write.Table is null)
            return false;
        if (write.Verb is "INSERT" or "UPDATE" or "DELETE" or "REPLACE"
            && AllowlistedTables.Contains(write.Table))
            return true;
        // CREATE TABLE IF NOT EXISTS user_preferences (PrefDb
        // bootstrap before any license snapshot exists).
        if (write.Verb == "CREATE"
            && statement.Contains("user_preferences", StringComparison.OrdinalIgnoreCase))
            return true;
        if (write.Verb == "UPDATE"
            && string.Equals(write.Table, "users", StringComparison.OrdinalIgnoreCase))
        {
            var set = SetClauseRegex().Match(statement);
            if (!set.Success)
                return false;
            var columns = set.Groups[1].Value
                .Split(',')
                .Select(part => part.Split('=')[0].Trim().Trim('"', '`', '[', ']'))
                .Where(column => column.Length > 0)
                .ToList();
            return columns.Count > 0 && columns.All(LoginColumns.Contains);
        }
        return false;
    }

    private static string? ModuleForTable(string? table)
    {
        if (string.IsNullOrEmpty(table))
            return null;
        if (table.StartsWith("pos_", StringComparison.OrdinalIgnoreCase))
            return "POS";
        if (table.StartsWith("hr_", StringComparison.OrdinalIgnoreCase))
            return "HR";
        if (table.StartsWith("mfg_", StringComparison.OrdinalIgnoreCase))
            return "MFG";
        if (table.StartsWith("crm_", StringComparison.OrdinalIgnoreCase))
            return "CRM";
        return null;
    }

    private static Write? Classify(string statement)
    {
        var verb = FirstKeywordRegex().Match(statement);
        if (!verb.Success)
            return null;
        var keyword = verb.Groups[1].Value.ToUpperInvariant();
        switch (keyword)
        {
            case "SELECT":
            case "PRAGMA":
            case "EXPLAIN":
            case "SHOW":
            case "VALUES":
            case "TABLE":
                // SELECT ... INTO creates a table (PostgreSQL).
                return SelectIntoRegex().IsMatch(statement)
                    ? new Write("CREATE", TargetTable(statement, "INTO"))
                    : null;
            case "INSERT":
            case "REPLACE":
                return new Write(keyword, TargetTable(statement, "INTO"));
            case "UPDATE":
                return new Write(keyword, TargetTable(statement, "UPDATE"));
            case "DELETE":
                return new Write(keyword, TargetTable(statement, "FROM"));
            case "MERGE":
                return new Write(keyword, TargetTable(statement, "INTO"));
            case "WITH":
                // Data-modifying CTE: WITH x AS (INSERT/UPDATE/
                // DELETE ... RETURNING ...) SELECT ...
                var inner = CteWriteRegex().Match(statement);
                if (!inner.Success)
                    return null;
                var innerVerb = inner.Groups[1].Value.ToUpperInvariant();
                var anchor = innerVerb switch
                {
                    "INSERT" or "REPLACE" => "INTO",
                    "UPDATE" => "UPDATE",
                    _ => "FROM",
                };
                return new Write(innerVerb, TargetTable(statement, anchor));
            case "CREATE":
            case "ALTER":
            case "DROP":
            case "TRUNCATE":
            case "GRANT":
            case "REVOKE":
            case "VACUUM":
            case "REINDEX":
            case "ATTACH":
            case "DETACH":
            case "COPY":
            case "CALL":
                return new Write(keyword, null);
            default:
                // Unknown leading keyword: fail closed only for
                // known write verbs handled above; transaction
                // control (BEGIN/COMMIT/ROLLBACK/SAVEPOINT/SET)
                // and reads pass.
                return null;
        }
    }

    private static string? TargetTable(string statement, string anchor)
    {
        var match = Regex.Match(
            statement,
            $@"\b{anchor}\s+(?:ONLY\s+)?(?:public\.)?""?([A-Za-z_][A-Za-z0-9_]*)""?",
            RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static IEnumerable<string> SplitStatements(string sql)
    {
        // Strip literals/comments first so a ';' or write verb
        // inside a string cannot split or misclassify a read.
        var cleaned = DollarQuotedRegex().Replace(sql, "''");
        cleaned = StringLiteralRegex().Replace(cleaned, "''");
        cleaned = BlockCommentRegex().Replace(cleaned, " ");
        cleaned = LineCommentRegex().Replace(cleaned, " ");
        foreach (var part in cleaned.Split(';'))
        {
            var statement = part.Trim();
            if (statement.Length > 0)
                yield return statement;
        }
    }

    [GeneratedRegex(@"^\s*\(?\s*([A-Za-z]+)")]
    private static partial Regex FirstKeywordRegex();

    [GeneratedRegex(@"\bINTO\s+""?[A-Za-z_]")]
    private static partial Regex SelectIntoRegex();

    [GeneratedRegex(@"\(\s*(INSERT|UPDATE|DELETE|REPLACE)\b", RegexOptions.IgnoreCase)]
    private static partial Regex CteWriteRegex();

    [GeneratedRegex(@"\bSET\b(.+?)(?:\bWHERE\b|\bFROM\b|\bRETURNING\b|$)",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex SetClauseRegex();

    [GeneratedRegex(@"\$[A-Za-z_]*\$.*?\$[A-Za-z_]*\$", RegexOptions.Singleline)]
    private static partial Regex DollarQuotedRegex();

    [GeneratedRegex(@"'(?:[^']|'')*'")]
    private static partial Regex StringLiteralRegex();

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex BlockCommentRegex();

    [GeneratedRegex(@"--[^\n]*")]
    private static partial Regex LineCommentRegex();
}
