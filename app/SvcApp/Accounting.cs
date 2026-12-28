// ========================================================================
// FILE: Services/Accounting.cs
// PROJECT: SHOUTECH ERP — Accounting (COA + journal service)
// Merged: IAccServ + AccServ + AccRepo
// ========================================================================

#nullable enable

using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using System;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.App.Views;
using ShouTech.Domain;

namespace ShouTech.App.Services
{

    // ========== IAccServ.cs ==========
/// <summary>
    /// Enterprise Accounting service interface (Journal entries).
    /// </summary>
    public interface IAccServ
    {
        Task<Guid> CreateJournalAsync(DateOnly entryDate, string description, string userId, CancellationToken ct = default);
        Task AddJournalLineAsync(
            Guid journalId, Guid accountId, decimal debit, decimal credit,
            string? costCenter, string? note, string userId, CancellationToken ct = default);
        Task PostJournalAsync(Guid journalId, string userId, CancellationToken ct = default);
        Task SoftDeleteDraftJournalAsync(Guid journalId, string userId, CancellationToken ct = default);
    }

    // ========== AccServ.cs ==========

    internal sealed class JournalLine
    {
        public Guid AccountId { get; init; }
        public decimal Debit { get; init; }
        public decimal Credit { get; init; }
        public string? CostCenter { get; init; }
        public string? Note { get; init; }
    }

    internal enum JournalStatus { Draft, Posted }

    internal sealed class JournalEntry
    {
        public Guid Id { get; init; }
        public DateOnly EntryDate { get; init; }
        public string Description { get; init; } = string.Empty;
        public string CreatedBy { get; init; } = string.Empty;
        public DateTimeOffset CreatedAtUtc { get; init; }
        public JournalStatus Status { get; set; } = JournalStatus.Draft;
        public string? PostedBy { get; set; }
        public DateTimeOffset? PostedAtUtc { get; set; }
        public bool IsDeleted { get; set; }
        public string? DeletedBy { get; set; }
        public List<JournalLine> Lines { get; } = new();

        public decimal TotalDebit => Lines.Sum(l => l.Debit);
        public decimal TotalCredit => Lines.Sum(l => l.Credit);
    }

/// <summary>
    /// Enterprise Accounting service (Journal entries).
    /// Protected by License + Permissions.
    /// </summary>
    public sealed class AccServ : IAccServ
    {
        private readonly ILicServ _lic;
        private readonly IPermServ _perm;

        private readonly Dictionary<Guid, JournalEntry> _journals = new();
        private readonly object _sync = new();

        public AccServ(ILicServ lic, IPermServ perm)
        {
            _lic = lic ?? throw new ArgumentNullException(nameof(lic));
            _perm = perm ?? throw new ArgumentNullException(nameof(perm));
        }

        public async Task<Guid> CreateJournalAsync(DateOnly entryDate, string description, string userId, CancellationToken ct = default)
        {
            await _lic.EnsureCanWriteAsync(ct);
            await _lic.EnsureModuleAsync(ModKey.Acc, ct);

            if (!_perm.Has(PermKey.AccCreate))
                throw new UnauthorizedAccessException("You do not have permission to create journal entries.");

            if (string.IsNullOrWhiteSpace(description))
                throw new ArgumentException("Description is required.");

            var journal = new JournalEntry
            {
                Id = Guid.NewGuid(),
                EntryDate = entryDate,
                Description = description.Trim(),
                CreatedBy = userId,
                CreatedAtUtc = DateTimeOffset.UtcNow
            };

            lock (_sync)
                _journals[journal.Id] = journal;

            return journal.Id;
        }

        public async Task AddJournalLineAsync(
            Guid journalId, Guid accountId, decimal debit, decimal credit,
            string? costCenter, string? note, string userId, CancellationToken ct = default)
        {
            await _lic.EnsureCanWriteAsync(ct);
            await _lic.EnsureModuleAsync(ModKey.Acc, ct);

            if (!_perm.Has(PermKey.AccCreate))
                throw new UnauthorizedAccessException("You do not have permission to modify journal entries.");

            if (debit < 0 || credit < 0)
                throw new ArgumentException("Debit and Credit cannot be negative.");
            if (debit > 0 && credit > 0)
                throw new ArgumentException("A line cannot have both debit and credit.");
            if (debit == 0 && credit == 0)
                throw new ArgumentException("Either debit or credit must have a value.");

            lock (_sync)
            {
                var journal = GetOpenJournal(journalId);
                journal.Lines.Add(new JournalLine
                {
                    AccountId = accountId,
                    Debit = decimal.Round(debit, 4),
                    Credit = decimal.Round(credit, 4),
                    CostCenter = costCenter,
                    Note = note
                });
            }
        }

        private JournalEntry GetOpenJournal(Guid journalId)
        {
            if (!_journals.TryGetValue(journalId, out var journal) || journal.IsDeleted)
                throw new KeyNotFoundException("Journal entry not found.");
            if (journal.Status == JournalStatus.Posted)
                throw new InvalidOperationException(
                    "Posted journal entries are immutable. Correct via a reversing entry instead.");
            return journal;
        }

        public async Task PostJournalAsync(Guid journalId, string userId, CancellationToken ct = default)
        {
            await _lic.EnsureCanWriteAsync(ct);
            await _lic.EnsureModuleAsync(ModKey.Acc, ct);

            if (!_perm.Has(PermKey.AccPost))
                throw new UnauthorizedAccessException("You do not have permission to post journal entries.");

            lock (_sync)
            {
                var journal = GetOpenJournal(journalId);

                if (journal.Lines.Count < 2)
                    throw new InvalidOperationException(
                        "A journal entry must contain at least two lines before posting.");

                var totalDebit = decimal.Round(journal.TotalDebit, 4);
                var totalCredit = decimal.Round(journal.TotalCredit, 4);

                if (totalDebit <= 0 || totalCredit <= 0)
                    throw new InvalidOperationException(
                        "A journal entry with zero totals cannot be posted.");

                if (totalDebit != totalCredit)
                    throw new InvalidOperationException(
                        $"Unbalanced journal entry: total debit ({totalDebit:N2}) " +
                        $"does not equal total credit ({totalCredit:N2}). " +
                        $"Difference: {Math.Abs(totalDebit - totalCredit):N2}.");

                journal.Status = JournalStatus.Posted;
                journal.PostedBy = userId;
                journal.PostedAtUtc = DateTimeOffset.UtcNow;
            }
        }

        public async Task SoftDeleteDraftJournalAsync(Guid journalId, string userId, CancellationToken ct = default)
        {
            await _lic.EnsureCanWriteAsync(ct);
            await _lic.EnsureModuleAsync(ModKey.Acc, ct);

            if (!_perm.Has(PermKey.AccDelete))
                throw new UnauthorizedAccessException("You do not have permission to delete journal entries.");

            lock (_sync)
            {
                if (!_journals.TryGetValue(journalId, out var journal) || journal.IsDeleted)
                    throw new KeyNotFoundException("Journal entry not found.");

                if (journal.Status == JournalStatus.Posted)
                    throw new InvalidOperationException(
                        "Posted journal entries cannot be deleted. " +
                        "Issue a reversing entry to correct posted transactions.");

                journal.IsDeleted = true;
                journal.DeletedBy = userId;
            }
        }
    }

    // ========== AccRepo.cs ==========
/// <summary>
/// Persistent Chart of Accounts repository shared by the Account Card and COA window.
///
/// CANONICAL STORE (Fix Phase Step 2, migration 059): the one and only chart
/// table is <c>chart_of_accounts</c> — the same table JournalRepository, the
/// posting triggers, ChequeRepository and MasterCardRepository use, and the
/// table <c>journal_entry_lines.account_id</c> references. The legacy
/// <c>accounts</c> table (integer id, company CODE key, cached balances) was
/// merged into it by migration 059 and dropped; nothing reads or writes it.
///
/// Consequences of the unified model:
///   * Company scoping: chart rows are keyed by the company Guid
///     (companies.company_id). The shell carries the company CODE
///     (AppState.CurrentCompanyCode), so every entry point resolves
///     code -&gt; Guid through the companies row first (the same resolution
///     JournalRepository.ResolveCompanyIdAsync performs for JrnWin).
///   * Balances are NEVER stored: AccRec.Balance/Debit/Credit are computed
///     at load from POSTED journal_entry_lines (status 1 Posted + 2 Reversed original, netting the compensating reversal). The old cached
///     accounts.balance/debit/credit columns are gone (sweep defect C-2).
///   * Parent linkage is by parent_account_id (Guid FK), not by code text:
///     renaming a parent code can no longer orphan its children (C-6), and
///     renumbering only rewrites descendant CODES.
///   * The lifecycle guard (C-3) checks journal_entry_lines by the account
///     Guid — the reference that was structurally invisible when journal
///     lines held Guids and the guard compared integer ids.
/// Provider-specific SQL is isolated here so the UI remains database-neutral.
/// </summary>
internal static class AccRepo
{
    private static readonly object SchemaGate = new();
    private static readonly HashSet<string> SchemaReadyDatabases = new(StringComparer.Ordinal);

    internal sealed record AccRec(
        string Id,
        string Code,
        string? ParentCode,
        string Name,
        string NameEn,
        string PostingMode,
        string Status,
        string Risk,
        string CostCenter,
        bool Reconcile,
        bool Taxable,
        bool ForeignCurrency,
        bool CostRequired,
        bool Budget,
        bool IsDefault,
        decimal TaxRate,
        string Description,
        decimal Balance,
        decimal Debit,
        decimal Credit,
        // Account-card completion fields (migration 118, R2e):
        // optional parameters so existing constructions (incl.
        // Kern.Tests) keep compiling unchanged.
        string? ClosingCode = null,
        string WarningSide = "NONE",
        string AccountSide = "BOTH",
        decimal EstimatedBudget = 0,
        string? CurrencyCode = null,
        decimal ExchangeParity = 1,
        string? ReconciliationDate = null,
        string? AccountRole = null,
        string? SystemRole = null);

    internal sealed record AccountGuard(bool CanDelete, bool CanDisable, IReadOnlyList<string> Reasons);

    /// <summary>
    /// Fallback account type for a newly created top-level account. Child
    /// accounts inherit their parent's stored account type in SQL, so custom
    /// account numbering never changes the accounting nature of an account.
    /// Existing accounts retain their classification when they are renumbered.
    /// </summary>
    internal static string AccountTypeForCode(string code)
    {
        var root = string.IsNullOrWhiteSpace(code) ? string.Empty : code.Trim()[..1];
        return root switch
        {
            "1" => "ASSET",
            "2" => "LIABILITY",
            "3" => "REVENUE",
            "4" or "5" or "6" => "EXPENSE",
            _ => "EXPENSE"
        };
    }

    private static bool IsPg => DatabaseRuntime.IsPostgreSql();
    private static string FalseLiteral => IsPg ? "FALSE" : "0";
    private static string TrueLiteral => IsPg ? "TRUE" : "1";

    /// <summary>Binds a company Guid in the provider's native shape (uuid on PostgreSQL, text on SQLite).</summary>
    private static object CompanyValue(string companyGuid)
        => IsPg ? Guid.Parse(companyGuid) : companyGuid;

    /// <summary>Binds an account Guid in the provider's native shape.</summary>
    private static object AccountValue(string accountGuid)
        => IsPg ? Guid.Parse(accountGuid) : accountGuid;

    public static void EnsureSchema()
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            throw new InvalidOperationException("No connection to the current company database.");

        var normalizedConnectionString = IsPg
            ? cs
            : DatabaseRuntime.NormalizeSqliteConnectionString(cs);
        var cacheKey = (IsPg ? "postgresql:" : "sqlite:") + Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(normalizedConnectionString)));

        using var connection = Open(cs);
        lock (SchemaGate)
        {
            if (!SchemaReadyDatabases.Contains(cacheKey))
            {
                using var command = connection.CreateCommand();
                command.CommandText = IsPg
                    ? "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = current_schema() AND table_name = 'chart_of_accounts';"
                    : "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'chart_of_accounts';";
                if (Convert.ToInt32(command.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture) != 1)
                    throw new InvalidOperationException("Chart of accounts schema is missing. Apply the provider migrations under dba/mig.");

                if (IsPg)
                {
                    using var addRole = connection.CreateCommand();
                    addRole.CommandText = """
                        ALTER TABLE chart_of_accounts ADD COLUMN IF NOT EXISTS account_role VARCHAR(40) NOT NULL DEFAULT '';
                        ALTER TABLE chart_of_accounts ADD COLUMN IF NOT EXISTS system_role VARCHAR(80);
                        """;
                    addRole.ExecuteNonQuery();
                }
                else
                {
                    var columnsFound = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    using (var columns = connection.CreateCommand())
                    {
                        columns.CommandText = "PRAGMA table_info(chart_of_accounts);";
                        using var reader = columns.ExecuteReader();
                        while (reader.Read())
                            columnsFound.Add(reader.GetString(1));
                    }
                    if (!columnsFound.Contains("account_role"))
                    {
                        using var addRole = connection.CreateCommand();
                        addRole.CommandText = "ALTER TABLE chart_of_accounts ADD COLUMN account_role TEXT NOT NULL DEFAULT '';";
                        addRole.ExecuteNonQuery();
                    }
                    if (!columnsFound.Contains("system_role"))
                    {
                        using var addSystemRole = connection.CreateCommand();
                        addSystemRole.CommandText = "ALTER TABLE chart_of_accounts ADD COLUMN system_role TEXT NULL;";
                        addSystemRole.ExecuteNonQuery();
                    }
                }

                SchemaReadyDatabases.Add(cacheKey);
            }
        }

        // Keep this idempotent assignment active after schema caching so
        // chart roots created later in the current session receive their role.
        using var seedRoles = connection.CreateCommand();
        seedRoles.CommandText = """
            UPDATE chart_of_accounts
            SET system_role = CASE account_code
                WHEN '1' THEN 'SYSTEM_ROOT_ASSETS'
                WHEN '2' THEN 'SYSTEM_ROOT_LIABILITIES'
                WHEN '3' THEN 'SYSTEM_ROOT_NET_REVENUE'
                WHEN '4' THEN 'SYSTEM_ROOT_NET_PURCHASES'
                WHEN '5' THEN 'SYSTEM_ROOT_GENERAL_EXPENSES'
                WHEN '6' THEN 'SYSTEM_ROOT_CLOSING'
            END
            WHERE parent_account_id IS NULL
              AND account_code IN ('1', '2', '3', '4', '5', '6')
              AND system_role IS NULL;
            """;
        seedRoles.ExecuteNonQuery();
    }

    /// <summary>
    /// Resolves the shell's company CODE to the canonical company Guid used
    /// by chart_of_accounts / journal tables. Falls back to the code itself
    /// when it already is a Guid, and to the code when the database carries
    /// no companies registry (single-tenant layout, where tenant tables key
    /// by the code itself).
    /// </summary>
    private static string ResolveCompanyGuid(DbConnection connection, DbTransaction? transaction)
    {
        var code = AppState.CurrentCompanyCode ?? string.Empty;
        if (string.IsNullOrWhiteSpace(code))
            throw new InvalidOperationException("There is no active company in the current session.");

        var hasCompanies = false;
        using (var probe = connection.CreateCommand())
        {
            probe.Transaction = transaction;
            probe.CommandText = IsPg
                ? "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = current_schema() AND table_name = 'companies';"
                : "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'companies';";
            hasCompanies = Convert.ToInt32(probe.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture) == 1;
        }

        if (hasCompanies)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT company_id FROM companies WHERE company_code = $code;";
            Add(command, "$code", code.Trim());
            var value = command.ExecuteScalar();
            if (value is not null and not DBNull)
                return Convert.ToString(value, CultureInfo.InvariantCulture)!;
        }

        if (Guid.TryParse(code.Trim(), out _))
            return code.Trim();

        if (!hasCompanies)
            return code.Trim();

        throw new InvalidOperationException(
            $"Active company '{code.Trim()}' could not be resolved to a database company ID.");
    }

    private static string SelectColumnsSql() => $"""
        SELECT CAST(a.account_id AS TEXT), a.account_code, p.account_code,
               COALESCE(a.name, a.account_name), a.account_name,
               CASE WHEN a.is_postable THEN 'Postable' ELSE 'Summary' END,
               CASE WHEN a.is_active THEN 'Active' ELSE 'Disabled' END,
               a.risk, a.cost_center_mode, a.allow_reconcile,
               a.taxable, a.foreign_currency, a.cost_required, a.budget, a.is_default,
               a.tax_rate, a.description,
               COALESCE(bal.d, 0), COALESCE(bal.cr, 0),
               cl.account_code,
               COALESCE(a.warning_side, 'NONE'), COALESCE(a.account_side, 'BOTH'),
               COALESCE(a.estimated_budget, 0), a.currency_code,
               COALESCE(a.exchange_parity, 1),
               CAST(a.reconciliation_date AS TEXT),
               COALESCE(a.account_role, ''), a.system_role
        FROM chart_of_accounts a
        LEFT JOIN chart_of_accounts p ON p.account_id = a.parent_account_id
        LEFT JOIN chart_of_accounts cl ON cl.account_id = a.closing_account_id
        LEFT JOIN (
            SELECT l.account_id AS aid, SUM(COALESCE(l.base_debit, l.debit)) AS d, SUM(COALESCE(l.base_credit, l.credit)) AS cr
            FROM journal_entry_lines l
            INNER JOIN journal_entries j ON j.journal_entry_id = l.journal_entry_id
            WHERE j.status IN (1, 2)
            GROUP BY l.account_id
        ) bal ON bal.aid = a.account_id
        """ + Environment.NewLine;

    public static List<AccRec> LoadAll()
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs)) return new();
        EnsureSchema();
        using var connection = Open(cs);
        var companyGuid = ResolveCompanyGuid(connection, null);
        using var command = connection.CreateCommand();
        command.CommandText = SelectColumnsSql() + $"""
            WHERE a.company_id = $company AND a.is_deleted = {FalseLiteral}
            ORDER BY a.account_code;
            """;
        Add(command, "$company", CompanyValue(companyGuid));
        using var reader = command.ExecuteReader();
        var result = new List<AccRec>();
        while (reader.Read())
            result.Add(Read(reader));
        return result;
    }

    /// <summary>Finds an active account by its company-scoped account code.</summary>
    public static AccRec? FindByCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return null;
        return LoadAll().FirstOrDefault(account =>
            string.Equals(account.Code, code.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Formats an account using the active UI language and keeps its code visible.</summary>
    public static string FormatAccountDisplay(AccRec? account)
    {
        if (account is null) return string.Empty;
        var isArabic = string.Equals(App.CurrentLanguageCode, "ar", StringComparison.OrdinalIgnoreCase);
        var name = isArabic
            ? (!string.IsNullOrWhiteSpace(account.Name) ? account.Name : account.NameEn)
            : (!string.IsNullOrWhiteSpace(account.NameEn) ? account.NameEn : account.Name);
        name = name?.Trim() ?? string.Empty;
        return string.IsNullOrWhiteSpace(name)
            ? account.Code.Trim()
            : $"{account.Code.Trim()} - {name}";
    }

    /// <summary>Resolves the explicitly default cash account or the only unambiguous cash account.</summary>
    public static string ResolveCashAccount()
        => ResolveSettlementAccount("CASH",
            "cash", "cash box", "cash on hand", "petty cash",
            "\u0635\u0646\u062F\u0648\u0642", "\u0646\u0642\u062F\u064A\u0629");

    /// <summary>Resolves the explicitly default bank account or the only unambiguous bank account.</summary>
    public static string ResolveBankAccount()
        => ResolveSettlementAccount("BANK",
            "bank", "banks", "bank account",
            "\u0628\u0646\u0643", "\u0645\u0635\u0631\u0641");

    private static string ResolveSettlementAccount(string accountRole, params string[] nameTerms)
    {
        try
        {
            var postable = LoadAll()
                .Where(account =>
                    string.Equals(account.PostingMode, "Postable", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(account.Status, "Active", StringComparison.OrdinalIgnoreCase))
                .ToList();

            var roleMatches = postable.Where(account =>
                string.Equals(account.AccountRole, accountRole, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var matches = roleMatches.Count > 0
                ? roleMatches
                : postable.Where(account =>
                    nameTerms.Any(term =>
                        account.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                        account.NameEn.Contains(term, StringComparison.OrdinalIgnoreCase)))
                    .ToList();

            var defaults = matches.Where(account => account.IsDefault).ToList();
            var selected = defaults.Count == 1
                ? defaults[0]
                : matches.Count == 1 ? matches[0] : null;
            return FormatAccountDisplay(selected);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "AccRepo.ResolveSettlementAccount");
            return string.Empty;
        }
    }
    /// <summary>Account codes used as closing targets
    /// (chart_of_accounts.closing_account_id) — the accounts the
    /// ShowClosingAccounts display option governs.</summary>
    public static HashSet<string> LoadClosingAccountCodes()
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var cs = DatabaseRuntime.GetConnectionString();
            if (string.IsNullOrWhiteSpace(cs)) return result;
            EnsureSchema();
            using var connection = Open(cs);
            var companyGuid = ResolveCompanyGuid(connection, null);
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT DISTINCT c.account_code FROM chart_of_accounts c
                JOIN chart_of_accounts a ON a.closing_account_id = c.account_id
                WHERE a.company_id = $company AND a.is_deleted = {FalseLiteral}
                  AND c.company_id = $company AND c.is_deleted = {FalseLiteral};
                """;
            Add(command, "$company", CompanyValue(companyGuid));
            using var reader = command.ExecuteReader();
            while (reader.Read())
                if (!reader.IsDBNull(0)) result.Add(reader.GetString(0));
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AccRepo.LoadClosingAccountCodes");
        }
        return result;
    }

    /// <summary>GL account codes bound to customers/suppliers
    /// (parties.gl_account_code) — the DistinguishCustomerAccounts
    /// display option marks these in the chart.</summary>
    public static HashSet<string> LoadPartyAccountCodes()
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var cs = DatabaseRuntime.GetConnectionString();
            if (string.IsNullOrWhiteSpace(cs)) return result;
            EnsureSchema();
            using var connection = Open(cs);
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT DISTINCT gl_account_code FROM parties
                WHERE company_id = $company AND is_deleted = {FalseLiteral}
                  AND gl_account_code IS NOT NULL AND gl_account_code <> '';
                """;
            Add(command, "$company", AppState.CurrentCompanyCode ?? string.Empty);
            using var reader = command.ExecuteReader();
            while (reader.Read())
                if (!reader.IsDBNull(0)) result.Add(reader.GetString(0));
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AccRepo.LoadPartyAccountCodes");
        }
        return result;
    }

    public enum AccountMatchKind { None, Exact, UniquePartial, Ambiguous }

    public sealed record AccountMatch(AccountMatchKind Kind, AccRec? Account, int MatchCount);

    /// <summary>
    /// The voucher-grid account matcher (owner grid spec item 5,
    /// mirroring the material matcher of item 3): an exact code or
    /// exact name resolves immediately; a partial name with exactly
    /// one POSTABLE match resolves; anything else reports Ambiguous
    /// (with the candidate count) or None so the caller can open the
    /// chart as the search window. Summary (group) accounts never
    /// match — journal lines post to leaf accounts only. In-memory
    /// over LoadAll: the chart is a bounded directory, and this
    /// keeps the matcher dialect-free. Failures are reported
    /// centrally and degrade to None, never thrown.
    /// </summary>
    public static AccountMatch MatchAccount(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new AccountMatch(AccountMatchKind.None, null, 0);
        try
        {
            var needle = LookupSearch.Normalize(text);
            var separatorIndex = text.IndexOf(" - ", StringComparison.Ordinal);
            var displayCode = separatorIndex >= 0 ? text[..separatorIndex].Trim() : text.Trim();
            var isLegacyCashLabel = string.Equals(text.Trim(), "Cash Account", StringComparison.OrdinalIgnoreCase);
            var isLegacyBankLabel = string.Equals(text.Trim(), "Bank Account", StringComparison.OrdinalIgnoreCase);
            var postable = LoadAll()
                .Where(a => string.Equals(a.PostingMode, "Postable", StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (isLegacyCashLabel || isLegacyBankLabel)
            {
                var legacyDisplay = isLegacyCashLabel ? ResolveCashAccount() : ResolveBankAccount();
                var legacySeparator = legacyDisplay.IndexOf(" - ", StringComparison.Ordinal);
                var legacyCode = legacySeparator >= 0 ? legacyDisplay[..legacySeparator].Trim() : legacyDisplay.Trim();
                var legacyAccount = postable.FirstOrDefault(a =>
                    string.Equals(a.Code, legacyCode, StringComparison.OrdinalIgnoreCase));
                if (legacyAccount is not null)
                    return new AccountMatch(AccountMatchKind.Exact, legacyAccount, 1);
            }

            var exactByDisplayCode = postable.Where(a =>
                string.Equals(a.Code, displayCode, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exactByDisplayCode.Count == 1)
                return new AccountMatch(AccountMatchKind.Exact, exactByDisplayCode[0], 1);
            if (exactByDisplayCode.Count > 1)
                return new AccountMatch(AccountMatchKind.Ambiguous, null, exactByDisplayCode.Count);

            var exact = postable.Where(a =>
                LookupSearch.Normalize(a.Code) == needle
                || LookupSearch.Normalize(a.Name) == needle
                || LookupSearch.Normalize(a.NameEn) == needle).ToList();
            if (exact.Count == 1)
                return new AccountMatch(AccountMatchKind.Exact, exact[0], 1);
            if (exact.Count > 1)
                return new AccountMatch(AccountMatchKind.Ambiguous, null, exact.Count);

            var partial = postable
                .Select(a => new
                {
                    Account = a,
                    Score = Math.Max(
                        LookupSearch.MatchScore(a.Name, needle),
                        Math.Max(
                            LookupSearch.MatchScore(a.NameEn, needle),
                            LookupSearch.MatchScore(a.Code, needle, a.Code)))
                })
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .ToList();

            return partial.Count switch
            {
                1 => new AccountMatch(AccountMatchKind.UniquePartial, partial[0].Account, 1),
                > 1 => new AccountMatch(AccountMatchKind.Ambiguous, null, partial.Count),
                _ => new AccountMatch(AccountMatchKind.None, null, 0),
            };
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "AccRepo.MatchAccount");
            return new AccountMatch(AccountMatchKind.None, null, 0);
        }
    }

    public static AccRec? FindById(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs)) return null;
        EnsureSchema();
        using var connection = Open(cs);
        var companyGuid = ResolveCompanyGuid(connection, null);
        using var command = connection.CreateCommand();
        command.CommandText = SelectColumnsSql() + $"""
            WHERE a.company_id = $company AND a.account_id = $id AND a.is_deleted = {FalseLiteral};
            """;
        Add(command, "$company", CompanyValue(companyGuid));
        Add(command, "$id", AccountValue(id));
        using var reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    public static string NextChildCode(string parentCode)
    {
        var normalized = RequireCode(parentCode);
        var rows = LoadAll().Where(x => string.Equals(x.ParentCode, normalized, StringComparison.OrdinalIgnoreCase));
        var suffixes = rows
            .Select(x => x.Code.Length > normalized.Length ? x.Code[normalized.Length..] : string.Empty)
            .Where(s => s.Length > 0 && s.All(char.IsDigit))
            .Select(s => new { Value = ParsePositive(s), Width = s.Length })
            .Where(x => x.Value > 0)
            .ToList();

        if (suffixes.Count == 0)
            return normalized + "01";

        var next = suffixes.Max(x => x.Value) + 1;
        var width = Math.Max(2, suffixes.Max(x => x.Width));
        var formatted = next.ToString(CultureInfo.InvariantCulture).PadLeft(width, '0');
        return normalized + formatted;
    }

    public static bool CodeExists(string code, string? excludeId = null)
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs)) return false;
        EnsureSchema();
        using var connection = Open(cs);
        var companyGuid = ResolveCompanyGuid(connection, null);
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(1) FROM chart_of_accounts WHERE company_id=$company AND account_code=$code AND is_deleted={FalseLiteral}" +
                              (!string.IsNullOrWhiteSpace(excludeId) ? " AND account_id<>$id" : "") + ";";
        Add(command, "$company", CompanyValue(companyGuid));
        Add(command, "$code", RequireCode(code));
        if (!string.IsNullOrWhiteSpace(excludeId)) Add(command, "$id", AccountValue(excludeId!));
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) > 0;
    }

    public static string Save(AccRec? current, AccRec value, bool renumberDescendants)
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            throw new InvalidOperationException("There is no connection to the current company database.");
        EnsureSchema();
        using var connection = Open(cs);
        using var transaction = connection.BeginTransaction();
        try
        {
            var id = SaveCore(connection, transaction, current, value, renumberDescendants);
            transaction.Commit();
            return id;
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    /// <summary>Transactional batch save (chart import): every row
    /// commits together or none does.</summary>
    public static void SaveMany(IReadOnlyList<(AccRec? Current, AccRec Value)> rows)
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            throw new InvalidOperationException("There is no connection to the current company database.");
        EnsureSchema();
        using var connection = Open(cs);
        using var transaction = connection.BeginTransaction();
        try
        {
            foreach (var (current, value) in rows)
                SaveCore(connection, transaction, current, value, renumberDescendants: false);
            transaction.Commit();
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    private static string SaveCore(DbConnection connection, DbTransaction transaction, AccRec? current, AccRec value, bool renumberDescendants)
    {
        {
            var companyGuid = ResolveCompanyGuid(connection, transaction);

            if (current is not null && !string.IsNullOrWhiteSpace(current.SystemRole))
            {
                var structuralChange =
                    !string.Equals(current.Code, value.Code, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(current.Name, value.Name, StringComparison.Ordinal) ||
                    !string.Equals(current.NameEn, value.NameEn, StringComparison.Ordinal) ||
                    !string.Equals(current.ParentCode, value.ParentCode, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(current.ClosingCode, value.ClosingCode, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(current.PostingMode, value.PostingMode, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(current.Status, value.Status, StringComparison.OrdinalIgnoreCase);
                if (structuralChange)
                    throw new InvalidOperationException("System chart classifications cannot be renamed, renumbered, moved, disabled, or made postable.");
            }

            if (current is not null
                && !string.Equals(current.Status, value.Status, StringComparison.OrdinalIgnoreCase)
                && string.Equals(value.Status, "Disabled", StringComparison.OrdinalIgnoreCase))
            {
                var guard = CheckLifecycleOnConnection(connection, transaction, current);
                if (!guard.CanDisable)
                    throw new InvalidOperationException(string.Join(Environment.NewLine, guard.Reasons));
            }

            var allowClosingRoot = value.SystemRole?.StartsWith("SYSTEM_CLOSING_", StringComparison.OrdinalIgnoreCase) == true;
            var parentId = ResolveParentId(connection, transaction, companyGuid, value.ParentCode, current?.Id, allowClosingRoot);
            var closingId = ResolveFinalAccountId(connection, transaction, companyGuid, value.ClosingCode, current?.Id);
            if (closingId is null && parentId is not null)
                closingId = ResolveInheritedFinalAccountId(connection, transaction, companyGuid, parentId);
            if (string.Equals(value.PostingMode, "Postable", StringComparison.OrdinalIgnoreCase)
                && HasFinalAccounts(connection, transaction, companyGuid)
                && closingId is null)
                throw new InvalidOperationException("A final account is required for every posting account.");

            if (current is null)
            {
                if (CodeExistsOnConnection(connection, transaction, companyGuid, value.Code, null))
                    throw new InvalidOperationException("The account number is already in use.");
                var newId = Guid.NewGuid();
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = InsertSql();
                Bind(insert, value, newId.ToString("D"), companyGuid, parentId, closingId);
                insert.ExecuteNonQuery();
                return newId.ToString("D");
            }

            if (!string.Equals(current.Code, value.Code, StringComparison.OrdinalIgnoreCase)
                && CodeExistsOnConnection(connection, transaction, companyGuid, value.Code, current.Id))
                throw new InvalidOperationException("The new account number is already in use.");

            // Descendants are discovered through their current parent
            // code. Renumber them before changing this parent's code, or
            // the old prefix will no longer match the linked child rows.
            if (!string.Equals(current.Code, value.Code, StringComparison.OrdinalIgnoreCase)
                && renumberDescendants
                && HasChildrenOnConnection(connection, transaction, current.Id))
            {
                RenumberDescendants(connection, transaction, companyGuid, current.Code, value.Code);
            }

            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = UpdateSql();
            Bind(update, value, current.Id, companyGuid, parentId, closingId);
            if (update.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("The account could not be saved because it no longer exists in the current company.");
            // When the code changes WITHOUT renumbering, children keep their
            // codes but stay linked: parentage is parent_account_id (this
            // row's Guid, unchanged), so there is nothing to re-point. The
            // legacy accounts model had to rewrite parent_code text here and
            // silently broke the code-prefix invariant (sweep defect C-6);
            // the unified model cannot desync the link itself.

            return current.Id;
        }
    }

    private static string? ResolveParentId(
        DbConnection connection, DbTransaction transaction, string companyGuid,
        string? parentCode, string? selfId, bool allowClosingRoot = false)
    {
        if (string.IsNullOrWhiteSpace(parentCode))
            return null;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT CAST(account_id AS TEXT), is_postable, COALESCE(system_role, '')
            FROM chart_of_accounts
            WHERE company_id=$company AND account_code=$code AND is_deleted={FalseLiteral};
            """;
        Add(command, "$company", CompanyValue(companyGuid));
        Add(command, "$code", parentCode.Trim());
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            throw new InvalidOperationException($"The parent account {parentCode.Trim()} could not be found in the current company.");
        var parentId = reader.GetString(0);
        var isPostable = Convert.ToBoolean(reader.GetValue(1), CultureInfo.InvariantCulture);
        var systemRole = reader.GetString(2);
        if (!string.IsNullOrWhiteSpace(selfId) && string.Equals(parentId, selfId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("An account cannot be a parent of itself.");
        if (isPostable)
            throw new InvalidOperationException("A posting account cannot be used as a parent. Choose a summary account.");
        if (systemRole.StartsWith("SYSTEM_CLOSING_", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("A final account cannot contain child accounts.");
        if (!allowClosingRoot
            && string.Equals(systemRole, "SYSTEM_ROOT_CLOSING", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The closing accounts root can contain only protected final accounts.");
        return parentId;
    }

    private static string? ResolveFinalAccountId(
        DbConnection connection, DbTransaction transaction, string companyGuid, string? closingCode, string? selfId)
    {
        if (string.IsNullOrWhiteSpace(closingCode))
            return null;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT CAST(account_id AS TEXT)
            FROM chart_of_accounts
            WHERE company_id=$company AND account_code=$code
              AND system_role LIKE 'SYSTEM_CLOSING_%'
              AND is_postable={FalseLiteral} AND is_deleted={FalseLiteral}
            LIMIT 1;
            """;
        Add(command, "$company", CompanyValue(companyGuid));
        Add(command, "$code", closingCode.Trim());
        var value = command.ExecuteScalar();
        if (value is null or DBNull)
            throw new InvalidOperationException($"The final account {closingCode.Trim()} is not a valid closing account.");
        var finalAccountId = Convert.ToString(value, CultureInfo.InvariantCulture)!;
        if (!string.IsNullOrWhiteSpace(selfId) && string.Equals(finalAccountId, selfId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("An account cannot be its own final account.");
        return finalAccountId;
    }

    private static string? ResolveInheritedFinalAccountId(
        DbConnection connection, DbTransaction transaction, string companyGuid, string parentId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            WITH RECURSIVE account_path(account_id, parent_account_id, account_code, system_role, closing_account_id, depth) AS (
                SELECT account_id, parent_account_id, account_code, COALESCE(system_role, ''), closing_account_id, 0
                FROM chart_of_accounts
                WHERE account_id=$parent AND company_id=$company AND is_deleted={FalseLiteral}
                UNION ALL
                SELECT p.account_id, p.parent_account_id, p.account_code, COALESCE(p.system_role, ''), p.closing_account_id, ap.depth + 1
                FROM chart_of_accounts p
                INNER JOIN account_path ap ON p.account_id=ap.parent_account_id
                WHERE p.company_id=$company AND p.is_deleted={FalseLiteral} AND ap.depth < 32
            )
            SELECT account_code, system_role, CAST(closing_account_id AS TEXT)
            FROM account_path
            ORDER BY depth;
            """;
        Add(command, "$company", CompanyValue(companyGuid));
        object parentValue = DatabaseRuntime.IsPostgreSql() ? Guid.Parse(parentId) : parentId;
        Add(command, "$parent", parentValue);
        using var reader = command.ExecuteReader();
        var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? rootCode = null;
        while (reader.Read())
        {
            rootCode = reader.GetString(0);
            var role = reader.GetString(1);
            if (!string.IsNullOrWhiteSpace(role))
                roles.Add(role);
            if (!reader.IsDBNull(2))
                return reader.GetString(2);
        }

        string? finalCode = null;
        if (roles.Contains("SYSTEM_CLASS_COST_OF_SALES")
            || roles.Contains("SYSTEM_ROOT_NET_PURCHASES")
            || roles.Contains("SYSTEM_ROOT_NET_REVENUE"))
            finalCode = "61";
        else if (roles.Contains("SYSTEM_ROOT_GENERAL_EXPENSES"))
            finalCode = "62";
        else if (roles.Contains("SYSTEM_ROOT_ASSETS")
            || roles.Contains("SYSTEM_ROOT_LIABILITIES")
            || roles.Any(role => role.StartsWith("SYSTEM_CLASS_", StringComparison.OrdinalIgnoreCase)))
            finalCode = "63";
        else if (!string.IsNullOrWhiteSpace(rootCode))
        {
            finalCode = rootCode[0] switch
            {
                '1' or '2' => "63",
                '3' or '4' => "61",
                '5' => "62",
                _ => null
            };
        }
        if (string.IsNullOrWhiteSpace(finalCode))
            return null;

        // Parent-based inference is a convenience, not an explicit mapping.
        // Small/custom charts may not define the standard closing accounts;
        // in that case leave the account unmapped and let SaveCore enforce
        // the requirement only when the company actually has closing accounts.
        using (var candidate = connection.CreateCommand())
        {
            candidate.Transaction = transaction;
            candidate.CommandText = $"""
                SELECT 1
                FROM chart_of_accounts
                WHERE company_id=$company AND account_code=$code
                  AND system_role LIKE 'SYSTEM_CLOSING_%'
                  AND is_postable={FalseLiteral} AND is_deleted={FalseLiteral}
                LIMIT 1;
                """;
            Add(candidate, "$company", CompanyValue(companyGuid));
            Add(candidate, "$code", finalCode);
            if (candidate.ExecuteScalar() is null)
                return null;
        }

        return ResolveFinalAccountId(connection, transaction, companyGuid, finalCode, null);
    }

    private static bool HasFinalAccounts(DbConnection connection, DbTransaction transaction, string companyGuid)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT 1 FROM chart_of_accounts
            WHERE company_id=$company AND system_role LIKE 'SYSTEM_CLOSING_%'
              AND is_postable={FalseLiteral} AND is_deleted={FalseLiteral}
            LIMIT 1;
            """;
        Add(command, "$company", CompanyValue(companyGuid));
        var value = command.ExecuteScalar();
        return value is not null && value is not DBNull;
    }

    public static string? SuggestFinalAccountCode(string? parentCode)
    {
        if (string.IsNullOrWhiteSpace(parentCode))
            return null;
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            return null;
        EnsureSchema();
        using var connection = Open(cs);
        using var transaction = connection.BeginTransaction();
        var companyGuid = ResolveCompanyGuid(connection, transaction);
        var parentId = ResolveParentId(connection, transaction, companyGuid, parentCode, null);
        if (parentId is null)
            return null;
        var finalAccountId = ResolveInheritedFinalAccountId(connection, transaction, companyGuid, parentId);
        if (finalAccountId is null)
            return null;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT account_code FROM chart_of_accounts WHERE company_id=$company AND account_id=$id;";
        Add(command, "$company", CompanyValue(companyGuid));
        object finalValue = DatabaseRuntime.IsPostgreSql() ? Guid.Parse(finalAccountId) : finalAccountId;
        Add(command, "$id", finalValue);
        var result = command.ExecuteScalar();
        transaction.Commit();
        return result is null or DBNull ? null : Convert.ToString(result, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Performs a conservative, company-scoped lifecycle check. Any detected financial
    /// or master-data reference blocks delete/disable. The check is repeated inside the
    /// write transaction so the UI can never bypass the business rule through a race.
    /// </summary>
    public static AccountGuard CheckLifecycle(AccRec account)
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            throw new InvalidOperationException("There is no connection to the current company database.");

        EnsureSchema();
        using var connection = Open(cs);
        using var transaction = connection.BeginTransaction();
        return CheckLifecycleOnConnection(connection, transaction, account);
    }

    /// <summary>
    /// Soft-deletes an account (recycle bin) only when it is completely unused and has no children.
    /// </summary>
    public static void Delete(AccRec account)
    {
        if (string.IsNullOrWhiteSpace(account.Id))
            throw new InvalidOperationException("The account is not eligible for deletion.");

        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            throw new InvalidOperationException("There is no connection to the current company database.");

        EnsureSchema();
        using var connection = Open(cs);
        using var transaction = connection.BeginTransaction();
        try
        {
            var companyGuid = ResolveCompanyGuid(connection, transaction);
            var guard = CheckLifecycleOnConnection(connection, transaction, account);
            if (!guard.CanDelete)
                throw new InvalidOperationException(string.Join(Environment.NewLine, guard.Reasons));

            if (HasChildrenOnConnection(connection, transaction, account.Id))
                throw new InvalidOperationException("The account cannot be deleted because it has child accounts. Delete the child accounts first.");

            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"""
                UPDATE chart_of_accounts
                SET is_deleted={TrueLiteral}, deleted_at=CURRENT_TIMESTAMP, deleted_by=$deletedBy
                WHERE company_id=$company AND account_id=$id AND is_deleted={FalseLiteral};
                """;
            Add(command, "$company", CompanyValue(companyGuid));
            Add(command, "$id", AccountValue(account.Id));
            Add(command, "$deletedBy", AppState.CurrentUser?.Username);
            if (command.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("The account could not be moved to the recycle bin because it no longer exists in the current company.");

            transaction.Commit();
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    private static AccountGuard CheckLifecycleOnConnection(DbConnection connection, DbTransaction transaction, AccRec account)
    {
        var reasons = new List<string>();
        if (!string.IsNullOrWhiteSpace(account.SystemRole))
            reasons.Add("System chart classifications are protected and cannot be deleted or disabled.");

        // C-2/C-3 fix: the financial-activity test is computed LIVE from
        // posted journal lines for THIS account's Guid — never from stored
        // counters (the legacy accounts.balance/debit/credit columns were
        // never maintained, so the old guard saw 0 forever and let posted-to
        // accounts be deleted).
        var (postedDebit, postedCredit) = PostedTotalsOnConnection(connection, transaction, account.Id);
        if (postedDebit != 0 || postedCredit != 0 || account.Balance != 0 || account.Debit != 0 || account.Credit != 0)
            reasons.Add("The account has a balance or financial activity.");

        if (HasChildrenOnConnection(connection, transaction, account.Id))
            reasons.Add("The account has child accounts.");

        // Any journal reference at all (draft lines included) blocks
        // delete/disable: removing the account would orphan the entry.
        if (postedDebit == 0 && postedCredit == 0
            && JournalReferenceCountOnConnection(connection, transaction, account.Id) > 0)
            reasons.Add("The account is referenced by journal entries.");

        foreach (var reference in FindAccountReferences(connection, transaction, account))
        {
            if (!reasons.Any(x => string.Equals(x, reference, StringComparison.OrdinalIgnoreCase)))
                reasons.Add(reference);
        }

        var canDelete = reasons.Count == 0;
        return new AccountGuard(canDelete, canDelete, reasons);
    }

    private static (decimal Debit, decimal Credit) PostedTotalsOnConnection(DbConnection connection, DbTransaction transaction, string accountId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT COALESCE(SUM(COALESCE(l.base_debit, l.debit)), 0), COALESCE(SUM(COALESCE(l.base_credit, l.credit)), 0)
            FROM journal_entry_lines l
            INNER JOIN journal_entries j ON j.journal_entry_id = l.journal_entry_id
            WHERE l.account_id = $id AND j.status IN (1, 2);
            """;
        Add(command, "$id", AccountValue(accountId));
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return (0m, 0m);
        return (Convert.ToDecimal(reader.GetValue(0), CultureInfo.InvariantCulture),
                Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture));
    }

    private static long JournalReferenceCountOnConnection(DbConnection connection, DbTransaction transaction, string accountId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(1) FROM journal_entry_lines WHERE account_id = $id;";
        Add(command, "$id", AccountValue(accountId));
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static List<string> FindAccountReferences(DbConnection connection, DbTransaction transaction, AccRec account)
    {
        var references = new List<string>();
        foreach (var table in GetReferenceTables(connection, transaction))
        {
            if (string.Equals(table.Name, "chart_of_accounts", StringComparison.OrdinalIgnoreCase))
                continue;
            // Journal lines are checked explicitly (and with a clearer
            // message) in CheckLifecycleOnConnection.
            if (string.Equals(table.Name, "journal_entry_lines", StringComparison.OrdinalIgnoreCase))
                continue;

            foreach (var column in table.AccountColumns)
            {
                if (!ReferenceExists(connection, transaction, table, column, account))
                    continue;

                var tableName = table.Name.Replace('_', ' ');
                var columnName = column.Replace('_', ' ');
                var customerLike = table.Name.Contains("customer", StringComparison.OrdinalIgnoreCase)
                                   || table.Name.Contains("client", StringComparison.OrdinalIgnoreCase)
                                   || column.Contains("customer", StringComparison.OrdinalIgnoreCase)
                                   || column.Contains("client", StringComparison.OrdinalIgnoreCase);
                references.Add(customerLike
                    ? "The account is linked to a customer card. Remove the account link from the customer card first."
                    : $"The account is linked to data or operations in {tableName} ({columnName}).");
            }
        }

        return references;
    }

    private sealed record ReferenceTable(string Name, bool HasCompanyId, IReadOnlyList<string> AccountColumns);

    private static List<ReferenceTable> GetReferenceTables(DbConnection connection, DbTransaction transaction)
    {
        var columns = new List<(string Table, string Column)>();
        if (IsPg)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT table_name, column_name
                FROM information_schema.columns
                WHERE table_schema = current_schema()
                  AND table_name <> 'chart_of_accounts';
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
                columns.Add((reader.GetString(0), reader.GetString(1)));
        }
        else
        {
            var tableNames = new List<string>();
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%';";
                using var reader = command.ExecuteReader();
                while (reader.Read()) tableNames.Add(reader.GetString(0));
            }

            foreach (var table in tableNames)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = $"PRAGMA table_info(\"{EscapeIdentifier(table)}\");";
                using var reader = command.ExecuteReader();
                while (reader.Read()) columns.Add((table, reader.GetString(1)));
            }
        }

        return columns
            .GroupBy(x => x.Table, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var list = g.Select(x => x.Column).ToList();
                var customerLikeTable = g.Key.Contains("customer", StringComparison.OrdinalIgnoreCase)
                                        || g.Key.Contains("client", StringComparison.OrdinalIgnoreCase);
                var accountColumns = list.Where(x => IsAccountReferenceColumn(x)
                                                     || (customerLikeTable && x.Contains("account", StringComparison.OrdinalIgnoreCase)))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                return new ReferenceTable(g.Key,
                    list.Any(x => string.Equals(x, "company_id", StringComparison.OrdinalIgnoreCase)),
                    accountColumns);
            })
            .Where(x => x.AccountColumns.Count > 0)
            .ToList();
    }

    private static bool IsAccountReferenceColumn(string column)
    {
        var name = column.Trim().ToLowerInvariant();
        if (name is "account_id" or "account_code") return true;
        if (name.EndsWith("_account_id", StringComparison.Ordinal)) return true;
        if (name.EndsWith("_account_code", StringComparison.Ordinal)) return true;
        if (name.Contains("customer_account", StringComparison.Ordinal)) return true;
        if (name.Contains("client_account", StringComparison.Ordinal)) return true;
        if (name.Contains("ledger_account", StringComparison.Ordinal)) return true;
        if (name.Contains("receivable_account", StringComparison.Ordinal)) return true;
        if (name.Contains("payable_account", StringComparison.Ordinal)) return true;
        return false;
    }

    private static bool ReferenceExists(DbConnection connection, DbTransaction transaction, ReferenceTable table, string column, AccRec account)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var tableSql = QuoteIdentifier(table.Name);
        var columnSql = QuoteIdentifier(column);
        // Company predicate compares as TEXT against BOTH the resolved Guid
        // and the shell code, so Guid-keyed tables (journal family) and
        // code-keyed tables (documents family) are both scoped correctly on
        // either provider — the pre-unification code bound the integer
        // accounts id / the code indiscriminately, which is exactly why the
        // journal reference was invisible (C-3).
        var companyPredicate = table.HasCompanyId
            ? $" AND CAST({QuoteIdentifier("company_id")} AS TEXT) IN ($companyGuid, $companyCode)"
            : string.Empty;

        var isId = column.EndsWith("_id", StringComparison.OrdinalIgnoreCase);
        command.CommandText = isId
            ? $"SELECT COUNT(1) FROM {tableSql} WHERE {columnSql} IS NOT NULL AND CAST({columnSql} AS TEXT)=CAST($value AS TEXT){companyPredicate};"
            : $"SELECT COUNT(1) FROM {tableSql} WHERE {columnSql}=$value{companyPredicate};";

        Add(command, "$value", isId ? account.Id : account.Code);
        if (table.HasCompanyId)
        {
            var companyGuid = ResolveCompanyGuid(connection, transaction);
            Add(command, "$companyGuid", companyGuid);
            Add(command, "$companyCode", AppState.CurrentCompanyCode ?? string.Empty);
        }

        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
    }

    private static string QuoteIdentifier(string identifier) => $"\"{EscapeIdentifier(identifier)}\"";

    private static string EscapeIdentifier(string identifier) => identifier.Replace("\"", "\"\"", StringComparison.Ordinal);

    public static bool HasChildren(string code)
    {
        var normalized = RequireCode(code);
        return LoadAll().Any(x => string.Equals(x.ParentCode, normalized, StringComparison.OrdinalIgnoreCase));
    }

    private static bool HasChildrenOnConnection(DbConnection connection, DbTransaction transaction, string accountId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT COUNT(1) FROM chart_of_accounts WHERE parent_account_id=$parent AND is_deleted={FalseLiteral};";
        Add(command, "$parent", AccountValue(accountId));
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) > 0;
    }

    private static void RenumberDescendants(DbConnection connection, DbTransaction transaction, string companyGuid, string oldPrefix, string newPrefix)
    {
        var rows = new List<(string Id, string Code, string? ParentCode)>();
        using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = $"""
                SELECT CAST(a.account_id AS TEXT), a.account_code, p.account_code
                FROM chart_of_accounts a
                LEFT JOIN chart_of_accounts p ON p.account_id = a.parent_account_id
                WHERE a.company_id=$company AND a.is_deleted={FalseLiteral};
                """;
            Add(select, "$company", CompanyValue(companyGuid));
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                rows.Add((Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!, reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
            }
        }

        var byParent = rows
            .Where(x => !string.IsNullOrWhiteSpace(x.ParentCode))
            .GroupBy(x => x.ParentCode!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var descendants = new List<(string Id, string Code, string? ParentCode)>();
        var visited = new HashSet<string>();
        var queue = new Queue<string>();
        queue.Enqueue(oldPrefix);

        while (queue.Count > 0)
        {
            var parent = queue.Dequeue();
            if (!byParent.TryGetValue(parent, out var children))
                continue;

            foreach (var child in children)
            {
                if (!visited.Add(child.Id))
                    throw new InvalidOperationException("Accounts could not be renumbered because there is a cycle in the account tree.");

                if (!child.Code.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"The child account {child.Code} does not follow the parent account structure {oldPrefix}.");

                descendants.Add(child);
                queue.Enqueue(child.Code);
            }
        }

        if (descendants.Count == 0)
            return;

        var mapping = descendants
            .Select(x => (x.Id, Old: x.Code, New: newPrefix + x.Code[oldPrefix.Length..], x.ParentCode))
            .ToList();

        var targetCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in mapping)
        {
            if (!targetCodes.Add(item.New))
                throw new InvalidOperationException("Renumbering the child accounts would produce duplicate numbers.");
        }

        foreach (var item in mapping)
        {
            using var check = connection.CreateCommand();
            check.Transaction = transaction;
            check.CommandText = $"SELECT COUNT(1) FROM chart_of_accounts WHERE company_id=$company AND account_code=$code AND account_id<>$id AND is_deleted={FalseLiteral};";
            Add(check, "$company", CompanyValue(companyGuid));
            Add(check, "$code", item.New);
            Add(check, "$id", AccountValue(item.Id));
            if (Convert.ToInt64(check.ExecuteScalar(), CultureInfo.InvariantCulture) > 0)
                throw new InvalidOperationException($"Cannot renumber because the number {item.New} is already in use.");
        }

        // Two-phase rename through temporary codes so intermediate states
        // can never collide with the UNIQUE(company_id, account_code) index.
        // Parent links are Guids and are deliberately untouched.
        foreach (var item in mapping)
        {
            using var temp = connection.CreateCommand();
            temp.Transaction = transaction;
            temp.CommandText = "UPDATE chart_of_accounts SET account_code=$code, updated_at=CURRENT_TIMESTAMP WHERE company_id=$company AND account_id=$id;";
            Add(temp, "$company", CompanyValue(companyGuid));
            Add(temp, "$code", "__REN__" + item.Id);
            Add(temp, "$id", AccountValue(item.Id));
            temp.ExecuteNonQuery();
        }

        foreach (var item in mapping)
        {
            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = "UPDATE chart_of_accounts SET account_code=$new, updated_at=CURRENT_TIMESTAMP WHERE company_id=$company AND account_id=$id;";
            Add(update, "$company", CompanyValue(companyGuid));
            Add(update, "$new", item.New);
            Add(update, "$id", AccountValue(item.Id));
            update.ExecuteNonQuery();
        }
    }

    private static string InsertSql() => $"""
        INSERT INTO chart_of_accounts(account_id,company_id,account_code,account_name,name,account_type,account_role,
            parent_account_id,is_postable,is_active,is_deleted,risk,cost_center_mode,
            allow_reconcile,taxable,foreign_currency,cost_required,budget,is_default,tax_rate,description,
            closing_account_id,warning_side,account_side,estimated_budget,currency_code,exchange_parity,reconciliation_date)
        VALUES($id,$company,$code,$en,$ar,
            COALESCE((SELECT account_type FROM chart_of_accounts WHERE account_id=$parent AND company_id=$company),$type),
            COALESCE($role,''),$parent,$postable,$active,{FalseLiteral},$risk,$cc,$reconcile,$taxable,$foreign,$costreq,$budget,$default,$tax,$desc,
            $closing,$warnside,$accside,$estbudget,$currency,$parity,$recdate);
        """;

    private static string UpdateSql() => $"""
        UPDATE chart_of_accounts SET account_code=$code,account_name=$en,name=$ar,
            account_type=COALESCE((SELECT account_type FROM chart_of_accounts WHERE account_id=$parent AND company_id=$company),account_type),
            account_role=COALESCE($role,account_role),
            parent_account_id=$parent,is_postable=$postable,is_active=$active,risk=$risk,cost_center_mode=$cc,
            allow_reconcile=$reconcile,taxable=$taxable,foreign_currency=$foreign,cost_required=$costreq,
            budget=$budget,is_default=$default,tax_rate=$tax,description=$desc,
            closing_account_id=$closing,warning_side=$warnside,account_side=$accside,estimated_budget=$estbudget,
            currency_code=$currency,exchange_parity=$parity,reconciliation_date=$recdate,updated_at=CURRENT_TIMESTAMP
        WHERE company_id=$company AND account_id=$id AND is_deleted={FalseLiteral};
        """;

    private static void Bind(DbCommand command, AccRec value, string id, string companyGuid, string? parentId, string? closingId)
    {
        Add(command, "$id", AccountValue(id));
        Add(command, "$company", CompanyValue(companyGuid));
        Add(command, "$code", value.Code);
        Add(command, "$en", string.IsNullOrWhiteSpace(value.NameEn) ? value.Name : value.NameEn);
        Add(command, "$ar", value.Name);
        Add(command, "$type", AccountTypeForCode(value.Code));
        Add(command, "$role", value.AccountRole);
        Add(command, "$parent", parentId is null ? null : AccountValue(parentId));
        Add(command, "$postable", !string.Equals(value.PostingMode, "Summary", StringComparison.OrdinalIgnoreCase));
        Add(command, "$active", !string.Equals(value.Status, "Disabled", StringComparison.OrdinalIgnoreCase));
        Add(command, "$risk", value.Risk);
        Add(command, "$cc", value.CostCenter);
        Add(command, "$reconcile", value.Reconcile);
        Add(command, "$taxable", value.Taxable);
        Add(command, "$foreign", value.ForeignCurrency);
        Add(command, "$costreq", value.CostRequired);
        Add(command, "$budget", value.Budget);
        Add(command, "$default", value.IsDefault);
        Add(command, "$tax", value.TaxRate);
        Add(command, "$desc", value.Description);
        Add(command, "$closing", closingId is null ? null : AccountValue(closingId));
        Add(command, "$warnside", string.IsNullOrWhiteSpace(value.WarningSide) ? "NONE" : value.WarningSide);
        Add(command, "$accside", string.IsNullOrWhiteSpace(value.AccountSide) ? "BOTH" : value.AccountSide);
        Add(command, "$estbudget", value.EstimatedBudget);
        Add(command, "$currency", string.IsNullOrWhiteSpace(value.CurrencyCode) ? null : value.CurrencyCode);
        Add(command, "$parity", value.ExchangeParity <= 0 ? 1m : value.ExchangeParity);
        Add(command, "$recdate", string.IsNullOrWhiteSpace(value.ReconciliationDate) ? null : value.ReconciliationDate);
    }

    private static bool CodeExistsOnConnection(DbConnection connection, DbTransaction transaction, string companyGuid, string code, string? excludeId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT COUNT(1) FROM chart_of_accounts WHERE company_id=$company AND account_code=$code AND is_deleted={FalseLiteral}" +
                              (!string.IsNullOrWhiteSpace(excludeId) ? " AND account_id<>$id" : "") + ";";
        Add(command, "$company", CompanyValue(companyGuid));
        Add(command, "$code", code);
        if (!string.IsNullOrWhiteSpace(excludeId)) Add(command, "$id", AccountValue(excludeId!));
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) > 0;
    }

    private static AccRec Read(DbDataReader reader)
    {
        var debit = Convert.ToDecimal(reader.GetValue(17), System.Globalization.CultureInfo.InvariantCulture);
        var credit = Convert.ToDecimal(reader.GetValue(18), System.Globalization.CultureInfo.InvariantCulture);
        return new AccRec(
            Convert.ToString(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
            reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.GetString(3), reader.IsDBNull(4) ? string.Empty : reader.GetString(4),
            reader.GetString(5), reader.GetString(6), reader.GetString(7), reader.GetString(8),
            Convert.ToBoolean(reader.GetValue(9), System.Globalization.CultureInfo.InvariantCulture),
            Convert.ToBoolean(reader.GetValue(10), System.Globalization.CultureInfo.InvariantCulture),
            Convert.ToBoolean(reader.GetValue(11), System.Globalization.CultureInfo.InvariantCulture),
            Convert.ToBoolean(reader.GetValue(12), System.Globalization.CultureInfo.InvariantCulture),
            Convert.ToBoolean(reader.GetValue(13), System.Globalization.CultureInfo.InvariantCulture),
            Convert.ToBoolean(reader.GetValue(14), System.Globalization.CultureInfo.InvariantCulture),
            Convert.ToDecimal(reader.GetValue(15), System.Globalization.CultureInfo.InvariantCulture),
            reader.IsDBNull(16) ? string.Empty : reader.GetString(16),
            debit - credit, debit, credit,
            reader.IsDBNull(19) ? null : reader.GetString(19),
            reader.GetString(20), reader.GetString(21),
            Convert.ToDecimal(reader.GetValue(22), System.Globalization.CultureInfo.InvariantCulture),
            reader.IsDBNull(23) ? null : reader.GetString(23),
            Convert.ToDecimal(reader.GetValue(24), System.Globalization.CultureInfo.InvariantCulture),
            reader.IsDBNull(25) ? null : Convert.ToString(reader.GetValue(25), System.Globalization.CultureInfo.InvariantCulture),
            reader.IsDBNull(26) ? string.Empty : reader.GetString(26),
            reader.IsDBNull(27) ? null : reader.GetString(27));
    }

    private static DbConnection Open(string connectionString)
    {
        DbConnection connection = DatabaseRuntime.IsPostgreSql()
            ? new NpgsqlConnection(connectionString)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));
        connection.Open();
        return connection;
    }

    private static void Add(DbCommand command, string name, object? value)
    {
        var p = command.CreateParameter();
        p.ParameterName = name;
        p.Value = value ?? DBNull.Value;
        command.Parameters.Add(p);
    }

    private static string RequireCode(string code)
    {
        var value = code.Trim();
        if (value.Length == 0 || value.Any(c => !char.IsDigit(c)))
            throw new ArgumentException("The account number must consist of digits only.", nameof(code));
        return value;
    }

    private static long ParsePositive(string value) => long.TryParse(value, out var number) ? number : 0;
}

}
