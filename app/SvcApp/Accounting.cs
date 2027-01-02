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
                CreatedAtUtc = AppClock.UtcNowOffset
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
                journal.PostedAtUtc = AppClock.UtcNowOffset;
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
        // Canonical account_type (ASSET/LIABILITY/EQUITY/REVENUE/EXPENSE)
        // as stored / chosen by the user. Null means "not specified":
        // Save then preserves the stored type (existing account) or
        // inherits the parent's type (new account) instead of deriving
        // a type from the code's first digit.
        string? AccountType = null);

    internal sealed record AccountGuard(bool CanDelete, bool CanDisable, IReadOnlyList<string> Reasons);

    /// <summary>
    /// Normalizes a template / user / stored account-type token to the
    /// canonical chart_of_accounts.account_type vocabulary (the CHECK
    /// constraint's five values). Template tokens such as "Equity",
    /// "ContraAsset" and "Purchase" map onto EQUITY / ASSET / EXPENSE
    /// (a contra account keeps its statement family; its credit/debit
    /// nature lives in the balance side, not in a sixth type the
    /// reports do not know). Returns null for an unknown token so the
    /// caller can fall back deliberately instead of guessing.
    /// </summary>
    internal static string? NormalizeAccountType(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        var token = new string(raw.Where(char.IsLetter).ToArray()).ToUpperInvariant();
        return token switch
        {
            "ASSET" or "ASSETS" or "CONTRAASSET" or "CONTRAASSETS" => "ASSET",
            "LIABILITY" or "LIABILITIES" or "CONTRALIABILITY" or "CONTRALIABILITIES" => "LIABILITY",
            "EQUITY" or "CAPITAL" or "CONTRAEQUITY" => "EQUITY",
            "REVENUE" or "REVENUES" or "INCOME" or "CONTRAREVENUE" => "REVENUE",
            "EXPENSE" or "EXPENSES" or "PURCHASE" or "PURCHASES" or "COST" or "COSTS"
                or "COSTOFSALES" or "COGS" or "CONTRAEXPENSE" => "EXPENSE",
            _ => null
        };
    }

    /// <summary>
    /// LAST-RESORT account type derived from the code root. This is NOT
    /// the seeded templates' numbering (2101/2104 are equity, 301/302
    /// revenue, 401/402 and 501-523 expense), so it must never override
    /// a template, stored, parent, or user-chosen type. It is used only
    /// for a brand-new root account that carries no type information
    /// at all. Migration 175 repairs rows the old derivation mistyped.
    /// </summary>
    internal static string AccountTypeForCode(string code)
    {
        var root = string.IsNullOrWhiteSpace(code) ? string.Empty : code.Trim()[..1];
        return root switch
        {
            "1" => "ASSET",
            "2" => "LIABILITY",
            "3" => "EQUITY",
            "5" => "REVENUE",
            _ => "EXPENSE"
        };
    }

    /// <summary>
    /// Canonical semantic account_role for a SHIPPED template account,
    /// keyed by code AND type (migration 183's map, extended with the
    /// final-statement families 183 missed: direct labor, industrial,
    /// finance/tax, fixed assets, long-term liabilities, raw/finished
    /// inventory). Used only when seeding a new company from a
    /// template, so the persisted role — never a report-time code or
    /// name guess — drives classification (issue 39). A user-created
    /// or renumbered account keeps whatever role it carries; reports
    /// never re-derive it. Null = no operational role.
    /// </summary>
    internal static string? CanonicalAccountRole(string code, string type)
        => (code.Trim(), type.ToUpperInvariant()) switch
        {
            ("131", "ASSET") => "CASH",
            ("132", "ASSET") => "BANK",
            ("1201", "ASSET") => "RECEIVABLE",
            ("1203", "ASSET") => "INVENTORY",
            ("1210", "ASSET") => "RAW_INVENTORY",
            ("1211", "ASSET") => "WORK_IN_PROGRESS",
            ("1212", "ASSET") => "FINISHED_GOODS",
            ("1215", "ASSET") => "DELIVERED_NOT_BILLED",
            ("1216", "ASSET") => "SUPPLIER_ADVANCES",
            ("1217", "ASSET") => "POS_DRAWER_CLEARING",
            ("1205", "ASSET") => "INPUT_VAT",
            ("1101" or "1102" or "1103" or "1104" or "1105" or "1106"
                or "1107" or "1108", "ASSET") => "FIXED_ASSETS",
            ("1190", "ASSET") => "ACCUMULATED_DEPRECIATION",
            ("2201", "LIABILITY") => "PAYABLE",
            ("2203", "LIABILITY") => "GRNI",
            ("2205", "LIABILITY") => "OUTPUT_VAT",
            ("2206", "LIABILITY") => "CUSTOMER_ADVANCES",
            ("2215", "LIABILITY") => "WITHHOLDING_PAYABLE",
            ("2301" or "2302" or "2303", "LIABILITY")
                => "LONG_TERM_LIABILITY",
            ("2104", "EQUITY") => "RETAINED_EARNINGS",
            ("301", "REVENUE") => "SALES_REVENUE",
            ("302", "REVENUE") => "SALES_RETURNS",
            ("305", "REVENUE") => "SALES_DISCOUNTS",
            ("306", "REVENUE") => "OTHER_INCOME",
            ("307", "REVENUE") => "GAIN_ON_DISPOSAL",
            ("401", "EXPENSE") => "COGS",
            ("402", "EXPENSE") => "PURCHASES",
            ("403", "EXPENSE") => "PURCHASE_RETURNS",
            ("405", "EXPENSE") => "PURCHASE_DISCOUNTS",
            ("406", "EXPENSE") => "MANUFACTURING_VARIANCE",
            ("408", "EXPENSE") => "DIRECT_LABOR",
            ("409", "EXPENSE") => "APPLIED_OVERHEAD",
            ("415", "EXPENSE") => "PURCHASE_PRICE_VARIANCE",
            ("505", "EXPENSE") => "DEPRECIATION_EXPENSE",
            ("508", "EXPENSE") => "BANK_CHARGES",
            ("509", "EXPENSE") => "FX_LOSSES",
            ("515", "EXPENSE") => "FINANCE_COST",
            ("516", "EXPENSE") => "INCOME_TAX",
            ("517", "EXPENSE") => "ZAKAT_EXPENSE",
            ("518", "EXPENSE") => "MISC_EXPENSES",
            ("520" or "521" or "522" or "523", "EXPENSE")
                => "INDUSTRIAL_EXPENSE",
            _ => null
        };

    /// <summary>
    /// Canonical system_role for a shipped template account from its
    /// template ancestry: the 11/12/13 asset classes and 22/23
    /// liability classes are the template's own current/non-current
    /// structure, persisted at seed time so statements and ratios
    /// read a stable field instead of guessing from codes or names
    /// at report time (issue 39). Ancestors are template codes,
    /// nearest first; the account's own code is included by callers.
    /// </summary>
    internal static string? CanonicalSystemRole(
        IEnumerable<string> ancestorCodesNearestFirst)
    {
        foreach (var code in ancestorCodesNearestFirst)
        {
            var role = code.Trim() switch
            {
                "11" => "SYSTEM_CLASS_NON_CURRENT_ASSET",
                "12" or "13" => "SYSTEM_CLASS_CURRENT_ASSET",
                "22" => "SYSTEM_CLASS_CURRENT_LIABILITY",
                "23" => "SYSTEM_CLASS_NON_CURRENT_LIABILITY",
                _ => null
            };
            if (role is not null)
                return role;
        }
        return null;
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
        using var connection = Open(cs);
        using var command = connection.CreateCommand();
        command.CommandText = IsPg
            ? "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = current_schema() AND table_name = 'chart_of_accounts';"
            : "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'chart_of_accounts';";
        if (Convert.ToInt32(command.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture) != 1)
            throw new InvalidOperationException("Chart of accounts schema is missing. Apply the provider migrations under dba/mig.");
    }

    /// <summary>Writes an audit mark straight to a stored journal
    /// line (migration 201, Man 2026-12-24). Marking is audit
    /// annotation, not an edit: posted/reversed entries included,
    /// no amount changes, and a journal audit event (type 4,
    /// details naming line and colour) commits with it. Returns
    /// false pre-201 / unknown line so the mark rides the model.</summary>
    public static bool SetJournalLineMark(Guid entryId, int lineNumber,
        string? color, string actor)
    {
        if (entryId == Guid.Empty || lineNumber <= 0)
            return false;
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            return false;
        var mark = color?.Trim().ToLowerInvariant();
        if (mark is not ("yellow" or "green" or "red" or "blue"
                or "orange" or "purple"))
            mark = null;
        using var connection = Open(cs);
        using var tx = connection.BeginTransaction();
        using (var probe = connection.CreateCommand())
        {
            probe.Transaction = tx;
            probe.CommandText = IsPg
                ? "SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'journal_entry_lines' AND column_name = 'mark_color';"
                : "SELECT COUNT(*) FROM pragma_table_info('journal_entry_lines') WHERE name = 'mark_color';";
            if (Convert.ToInt32(probe.ExecuteScalar() ?? 0,
                    CultureInfo.InvariantCulture) != 1)
                return false;
        }
        int changed;
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText =
                "UPDATE journal_entry_lines SET mark_color=$mark WHERE journal_entry_id=$id AND line_number=$line;";
            Add(cmd, "$mark", mark);
            Add(cmd, "$id", IsPg ? entryId : entryId.ToString("D"));
            Add(cmd, "$line", lineNumber);
            changed = cmd.ExecuteNonQuery();
        }
        if (changed != 1)
            return false;
        using (var audit = connection.CreateCommand())
        {
            audit.Transaction = tx;
            audit.CommandText =
                "INSERT INTO journal_audit_events (journal_entry_id, event_type, actor, details) VALUES ($id, 4, $actor, $details);";
            Add(audit, "$id", IsPg ? entryId : entryId.ToString("D"));
            Add(audit, "$actor", string.IsNullOrWhiteSpace(actor)
                ? Environment.UserName : actor.Trim());
            Add(audit, "$details",
                $"Line mark line={lineNumber.ToString(CultureInfo.InvariantCulture)} color={mark ?? "none"}");
            audit.ExecuteNonQuery();
        }
        tx.Commit();
        return true;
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
               COALESCE(a.name_ar, a.account_name), a.account_name,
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
               a.account_type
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

    /// <summary>Cash/bank settlement account (receipt/payment vouchers
    /// are non-deferred: the header account is cash box or bank only).
    /// Template 131 cash / 132 bank and their descendants, or a
    /// postable account named cash/bank in either language.</summary>
    public static bool IsCashOrBank(AccRec account)
    {
        var code = account.Code.Trim();
        if (code.StartsWith("131", StringComparison.Ordinal) ||
            code.StartsWith("132", StringComparison.Ordinal))
            return true;
        string[] terms = { "cash", "bank", "\u0635\u0646\u062F\u0648\u0642",
            "\u0646\u0642\u062F\u064A\u0629", "\u0628\u0646\u0643",
            "\u0645\u0635\u0631\u0641" };
        return terms.Any(term =>
            account.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            account.NameEn.Contains(term, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Returns only active cash-box accounts eligible for invoice settlement.</summary>
    public static bool IsCashAccount(AccRec account)
    {
        var code = account.Code.Trim();
        if (code.StartsWith("132", StringComparison.Ordinal))
            return false;
        if (code.StartsWith("131", StringComparison.Ordinal))
            return true;
        string[] terms = { "cash", "cash box", "cash on hand", "petty cash",
            "\\u0635\\u0646\\u062F\\u0648\\u0642", "\\u0646\\u0642\\u062F\\u064A\\u0629" };
        return terms.Any(term =>
            account.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            account.NameEn.Contains(term, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Returns only active bank accounts eligible for invoice settlement.</summary>
    public static bool IsBankAccount(AccRec account)
    {
        var code = account.Code.Trim();
        if (code.StartsWith("131", StringComparison.Ordinal))
            return false;
        if (code.StartsWith("132", StringComparison.Ordinal))
            return true;
        string[] terms = { "bank", "banks", "bank account",
            "\\u0628\\u0646\\u0643", "\\u0645\\u0635\\u0631\\u0641" };
        return terms.Any(term =>
            account.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            account.NameEn.Contains(term, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Resolves the company cash account, preferring template code 131.</summary>
    public static string ResolveCashAccount()
        => ResolveSettlementAccount("131",
            "cash", "cash box", "cash on hand", "petty cash",
            "\u0635\u0646\u062F\u0648\u0642", "\u0646\u0642\u062F\u064A\u0629");

    /// <summary>Resolves the company bank account, preferring template code 132.</summary>
    public static string ResolveBankAccount()
        => ResolveSettlementAccount("132",
            "bank", "banks", "bank account",
            "\u0628\u0646\u0643", "\u0645\u0635\u0631\u0641");

    private static string ResolveSettlementAccount(string preferredCode, params string[] nameTerms)
    {
        try
        {
            var postable = LoadAll()
                .Where(account =>
                    string.Equals(account.PostingMode, "Postable", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(account.Status, "Active", StringComparison.OrdinalIgnoreCase))
                .ToList();

            var preferred = postable.FirstOrDefault(account =>
                string.Equals(account.Code, preferredCode, StringComparison.OrdinalIgnoreCase));
            if (preferred is not null)
                return FormatAccountDisplay(preferred);

            var matches = postable.Where(account =>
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
    /// mirroring the item matcher of item 3): an exact code or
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

    private static void RequireAccountPermission(params string[] keys)
    {
        if (AppState.CurrentUser is null) return;
        if (keys.Any(k => AppHost.Permissions.Has(k))) return;
        // Administrator semantics are the full catalog minus explicit
        // per-user denies (PermServ loader). Honour that here too: the
        // session permission load is asynchronous at sign-in, and an
        // administrator must not be locked out of the chart while it
        // is still in flight or after the catalog fallback. A
        // non-administrator without the grant is still denied below.
        if (AppState.CurrentUser.IsAdministrator
            && keys.Any(k => !AppHost.Permissions.IsExplicitlyDenied(k)))
            return;
        AppHost.Permissions.Require(keys[0], "ACCOUNTING");
        throw new InvalidOperationException("Permission denied for this account operation.");
    }

    public static string Save(AccRec? current, AccRec value, bool renumberDescendants)
    {
        RequireAccountPermission(current is null ? PermCat.Accounting.AccountCreate : PermCat.Accounting.AccountUpdate);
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
        RequireAccountPermission(PermCat.Accounting.AccountCreate, PermCat.Accounting.AccountUpdate);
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

            if (current is not null
                && !string.Equals(current.Status, value.Status, StringComparison.OrdinalIgnoreCase)
                && string.Equals(value.Status, "Disabled", StringComparison.OrdinalIgnoreCase))
            {
                var guard = CheckLifecycleOnConnection(connection, transaction, current);
                if (!guard.CanDisable)
                    throw new InvalidOperationException(string.Join(Environment.NewLine, guard.Reasons));
            }

            var parentId = ResolveParentId(connection, transaction, companyGuid, value.ParentCode, current?.Id);
            var closingId = ResolveParentId(connection, transaction, companyGuid, value.ClosingCode, current?.Id);
            var accountType = ResolveAccountType(connection, transaction, companyGuid, current, value, parentId);

            if (current is null)
            {
                if (CodeExistsOnConnection(connection, transaction, companyGuid, value.Code, null))
                    throw new InvalidOperationException("The account number is already in use.");
                var newId = Guid.NewGuid();
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = InsertSql();
                Bind(insert, value, newId.ToString("D"), companyGuid, parentId, closingId, accountType);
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
            Bind(update, value, current.Id, companyGuid, parentId, closingId, accountType);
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

    /// <summary>
    /// The account_type a save writes, in priority order: the validated
    /// user/template type carried on the record; the type already stored
    /// for an existing account (a save or renumber never re-derives it
    /// from the code); the parent account's stored type for a new child;
    /// and only then the code-root derivation for a new root account
    /// with no type information anywhere.
    /// </summary>
    private static string ResolveAccountType(
        DbConnection connection, DbTransaction transaction, string companyGuid,
        AccRec? current, AccRec value, string? parentId)
    {
        var chosen = NormalizeAccountType(value.AccountType);
        if (chosen is not null)
            return chosen;
        if (current is not null)
        {
            var stored = StoredAccountType(connection, transaction, companyGuid, current.Id);
            if (stored is not null)
                return stored;
        }
        if (!string.IsNullOrWhiteSpace(parentId))
        {
            var parent = StoredAccountType(connection, transaction, companyGuid, parentId);
            if (parent is not null)
                return parent;
        }
        return AccountTypeForCode(value.Code);
    }

    private static string? StoredAccountType(
        DbConnection connection, DbTransaction transaction, string companyGuid, string accountId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT account_type FROM chart_of_accounts WHERE company_id=$company AND account_id=$id;";
        Add(command, "$company", CompanyValue(companyGuid));
        Add(command, "$id", AccountValue(accountId));
        var raw = command.ExecuteScalar();
        return raw is null or DBNull
            ? null
            : NormalizeAccountType(Convert.ToString(raw, CultureInfo.InvariantCulture));
    }

    private static string? ResolveParentId(DbConnection connection, DbTransaction transaction, string companyGuid, string? parentCode, string? selfId)
    {
        if (string.IsNullOrWhiteSpace(parentCode))
            return null;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT CAST(account_id AS TEXT) FROM chart_of_accounts WHERE company_id=$company AND account_code=$code AND is_deleted={FalseLiteral};";
        Add(command, "$company", CompanyValue(companyGuid));
        Add(command, "$code", parentCode.Trim());
        var value = command.ExecuteScalar();
        if (value is null or DBNull)
            throw new InvalidOperationException($"The parent account {parentCode.Trim()} could not be found in the current company.");
        var parentId = Convert.ToString(value, CultureInfo.InvariantCulture)!;
        if (!string.IsNullOrWhiteSpace(selfId) && string.Equals(parentId, selfId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("An account cannot be a parent of itself.");
        return parentId;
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
        RequireAccountPermission(PermCat.Accounting.AccountDelete);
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
            // Renumbering rewrites the CODE only: account_type is the
            // account's statement family and must survive a renumber
            // (re-deriving it from the new code's first digit mistyped
            // e.g. equity 2104 and revenue 301).
            update.CommandText = "UPDATE chart_of_accounts SET account_code=$new, updated_at=CURRENT_TIMESTAMP WHERE company_id=$company AND account_id=$id;";
            Add(update, "$company", CompanyValue(companyGuid));
            Add(update, "$new", item.New);
            Add(update, "$id", AccountValue(item.Id));
            update.ExecuteNonQuery();
        }
    }

    private static string InsertSql() => $"""
        INSERT INTO chart_of_accounts(account_id,company_id,account_code,account_name,name_ar,account_type,
            parent_account_id,is_postable,is_active,is_deleted,risk,cost_center_mode,
            allow_reconcile,taxable,foreign_currency,cost_required,budget,is_default,tax_rate,description,
            closing_account_id,warning_side,account_side,estimated_budget,currency_code,exchange_parity,reconciliation_date)
        VALUES($id,$company,$code,$en,$ar,$type,$parent,$postable,$active,{FalseLiteral},$risk,$cc,$reconcile,$taxable,$foreign,$costreq,$budget,$default,$tax,$desc,
            $closing,$warnside,$accside,$estbudget,$currency,$parity,$recdate);
        """;

    private static string UpdateSql() => $"""
        UPDATE chart_of_accounts SET account_code=$code,account_name=$en,name_ar=$ar,account_type=$type,
            parent_account_id=$parent,is_postable=$postable,is_active=$active,risk=$risk,cost_center_mode=$cc,
            allow_reconcile=$reconcile,taxable=$taxable,foreign_currency=$foreign,cost_required=$costreq,
            budget=$budget,is_default=$default,tax_rate=$tax,description=$desc,
            closing_account_id=$closing,warning_side=$warnside,account_side=$accside,estimated_budget=$estbudget,
            currency_code=$currency,exchange_parity=$parity,reconciliation_date=$recdate,updated_at=CURRENT_TIMESTAMP
        WHERE company_id=$company AND account_id=$id AND is_deleted={FalseLiteral};
        """;

    private static void Bind(DbCommand command, AccRec value, string id, string companyGuid, string? parentId, string? closingId, string accountType)
    {
        Add(command, "$id", AccountValue(id));
        Add(command, "$company", CompanyValue(companyGuid));
        Add(command, "$code", value.Code);
        Add(command, "$en", string.IsNullOrWhiteSpace(value.NameEn) ? value.Name : value.NameEn);
        Add(command, "$ar", value.Name);
        Add(command, "$type", accountType);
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
            AccountType: reader.IsDBNull(26) ? null : Convert.ToString(reader.GetValue(26), System.Globalization.CultureInfo.InvariantCulture));
    }

    private static DbConnection Open(string connectionString)
    {
        DbConnection connection = DatabaseRuntime.IsPostgreSql()
            ? new ShouTech.Infrastructure.GuardedPgConnection(connectionString)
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
