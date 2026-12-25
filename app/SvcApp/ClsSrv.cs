using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Application.Services;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;

namespace ShouTech.App.Services;

public sealed record YearEndClosingResult(
    bool Created,
    Guid? JournalEntryId,
    string? DocumentNumber,
    decimal NetProfit,
    int RevenueAccountsClosed,
    int ExpenseAccountsClosed);

/// <summary>
/// Creates the posted income-statement closing journal in the final open
/// period. The final period must remain open until this journal is posted;
/// the normal period/year close engines then perform the subsequent locks.
/// </summary>
public static class ClsSrv
{
    private sealed class CompanyInfo
    {
        public CompanyInfo() { }
        public string CompanyId { get; set; } = string.Empty;
        public string CurrencyCode { get; set; } = string.Empty;
    }

    private sealed class AccountBalance
    {
        public AccountBalance() { }
        public string AccountId { get; set; } = string.Empty;
        public string AccountCode { get; set; } = string.Empty;
        public string AccountType { get; set; } = string.Empty;
        public string? ParentAccountId { get; set; }
        public bool IsPostable { get; set; }
        public bool IsActive { get; set; }
        public decimal Debit { get; set; }
        public decimal Credit { get; set; }
    }

    private sealed class AccountControl
    {
        public AccountControl() { }
        public string AccountType { get; set; } = string.Empty;
        public bool IsActive { get; set; }
        public bool IsDeleted { get; set; }
        public bool IsPostable { get; set; }
    }

    public static async Task<YearEndClosingResult> CreateClosingEntryAsync(
        OperationsService operations,
        string companyCode,
        long fiscalYearId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operations);
        if (string.IsNullOrWhiteSpace(companyCode))
            throw new ArgumentException("Company code is required.", nameof(companyCode));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fiscalYearId);
        if (string.IsNullOrWhiteSpace(userId))
            throw new ArgumentException("User is required.", nameof(userId));

        var years = await operations.GetFiscalYearsAsync(companyCode, cancellationToken).ConfigureAwait(false);
        var year = years.SingleOrDefault(x => x.Id == fiscalYearId)
            ?? throw new InvalidOperationException("The selected fiscal year does not belong to the current company.");
        if (year.IsClosed)
            throw new InvalidOperationException("The selected fiscal year is already closed.");

        if (!DateOnly.TryParse(year.StartDate[..Math.Min(10, year.StartDate.Length)], CultureInfo.InvariantCulture, out var startDate) ||
            !DateOnly.TryParse(year.EndDate[..Math.Min(10, year.EndDate.Length)], CultureInfo.InvariantCulture, out var endDate) ||
            endDate < startDate)
            throw new InvalidOperationException("The selected fiscal year has invalid date bounds.");

        var periods = (await operations.GetFiscalPeriodsAsync(companyCode, fiscalYearId, cancellationToken).ConfigureAwait(false))
            .OrderBy(x => x.PeriodNumber)
            .ToList();
        if (periods.Count != 12)
            throw new InvalidOperationException("The selected fiscal year must contain exactly 12 accounting periods before year-end closing.");

        DateOnly? previousEnd = null;
        for (var index = 0; index < periods.Count; index++)
        {
            var period = periods[index];
            if (period.PeriodNumber != index + 1 ||
                !DateOnly.TryParse(period.StartDate[..Math.Min(10, period.StartDate.Length)], CultureInfo.InvariantCulture, out var periodStart) ||
                !DateOnly.TryParse(period.EndDate[..Math.Min(10, period.EndDate.Length)], CultureInfo.InvariantCulture, out var periodEnd) ||
                periodEnd < periodStart)
                throw new InvalidOperationException("The fiscal-year periods contain an invalid number, date range, or sequence.");

            if (previousEnd.HasValue && periodStart != previousEnd.Value.AddDays(1))
                throw new InvalidOperationException("The fiscal-year periods must be contiguous and cannot contain gaps or overlaps.");
            if (index == 0 && periodStart != startDate)
                throw new InvalidOperationException("The first accounting period must begin on the fiscal-year start date.");
            if (index == periods.Count - 1 && periodEnd != endDate)
                throw new InvalidOperationException("The final accounting period must end on the fiscal-year end date.");

            previousEnd = periodEnd;
        }

        var finalPeriod = periods[^1];
        if (finalPeriod.Status != "OPEN")
            throw new InvalidOperationException("The final accounting period must remain open until the closing journal is posted.");
        if (periods.Take(periods.Count - 1).Any(x => x.Status is not ("CLOSED" or "LOCKED")))
            throw new InvalidOperationException("Close all earlier accounting periods in chronological order before creating the year-end closing journal.");

        var unposted = await operations.GetPeriodUnpostedItemsAsync(companyCode, finalPeriod.Id, cancellationToken).ConfigureAwait(false);
        if (unposted.Count > 0)
            throw new InvalidOperationException(
                $"The final period contains {unposted.Count} unposted item(s). Post or remove them before creating the closing journal.");

        var connectionString = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("The company database connection is not configured.");
        var isPostgres = DatabaseRuntime.IsPostgreSql();
        var provider = isPostgres ? "PostgreSQL" : "SQLite";
        await using var db = isPostgres
            ? (DbConnection)new NpgsqlConnection(connectionString)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));
        await db.OpenAsync(cancellationToken).ConfigureAwait(false);

        var company = await db.QuerySingleOrDefaultAsync<CompanyInfo>(new CommandDefinition("""
            SELECT CAST(company_id AS TEXT) AS CompanyId, currency_code AS CurrencyCode
            FROM companies
            WHERE company_code = @companyCode
              AND CAST(is_active AS TEXT) IN ('1', 'true')
              AND CAST(is_deleted AS TEXT) IN ('0', 'false')
            """, new { companyCode = companyCode.Trim() }, cancellationToken: cancellationToken))
            ?? throw new InvalidOperationException("The active company record could not be found.");

        if (!Guid.TryParse(company.CompanyId, out var companyId) || companyId == Guid.Empty)
            throw new InvalidOperationException("The company database identifier is invalid.");

        object companyKey = isPostgres ? companyId : company.CompanyId;
        object startKey = isPostgres ? startDate : startDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        object endKey = isPostgres ? endDate : endDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var closingReference = $"YE-CLOSE-{year.FiscalYear}";
        var existingCount = await db.ExecuteScalarAsync<long>(new CommandDefinition("""
            SELECT COUNT(*) FROM journal_entries
            WHERE CAST(company_id AS TEXT) = @companyId
              AND reference_number = @closingReference
              AND status <> 2
              AND CAST(is_deleted AS TEXT) IN ('0', 'false')
            """, new { companyId = company.CompanyId, closingReference }, cancellationToken: cancellationToken));
        if (existingCount > 0)
            throw new InvalidOperationException(
                $"A year-end closing journal already exists for fiscal year {year.FiscalYear} ({closingReference}). It must be reviewed or reversed before another closing journal can be created.");

        var balances = (await db.QueryAsync<AccountBalance>(new CommandDefinition("""
            SELECT CAST(a.account_id AS TEXT) AS AccountId,
                   a.account_code AS AccountCode,
                   a.account_type AS AccountType,
                   CAST(a.parent_account_id AS TEXT) AS ParentAccountId,
                   CAST(a.is_postable AS TEXT) IN ('1', 'true') AS IsPostable,
                   CAST(a.is_active AS TEXT) IN ('1', 'true') AS IsActive,
                   COALESCE(SUM(COALESCE(l.base_debit, l.debit)), 0) AS Debit,
                   COALESCE(SUM(COALESCE(l.base_credit, l.credit)), 0) AS Credit
            FROM chart_of_accounts a
            LEFT JOIN journal_entries e
              ON e.company_id = a.company_id
             AND e.entry_date BETWEEN @startDate AND @endDate
             AND e.status IN (1, 2)
             AND CAST(e.is_deleted AS TEXT) IN ('0', 'false')
            LEFT JOIN journal_entry_lines l
              ON l.journal_entry_id = e.journal_entry_id
             AND l.account_id = a.account_id
            WHERE a.company_id = @companyId
              AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
              AND a.account_type IN ('REVENUE', 'EXPENSE')
            GROUP BY a.account_id, a.account_code, a.account_type, a.parent_account_id
            ORDER BY a.account_code
            """, new { companyId = companyKey, startDate = startKey, endDate = endKey },
            cancellationToken: cancellationToken))).ToList();

        var activeBalances = balances
            .Where(x => x.IsPostable && Math.Abs(
                x.AccountType == "REVENUE" ? x.Credit - x.Debit : x.Debit - x.Credit) > 0.0001m)
            .ToList();
        if (activeBalances.Count == 0)
            return new YearEndClosingResult(false, null, null, 0m, 0, 0);
        var inactiveAccounts = activeBalances.Where(x => !x.IsActive).Select(x => x.AccountCode).ToArray();
        if (inactiveAccounts.Length > 0)
            throw new InvalidOperationException(
                "Reactivate these accounts before creating the closing journal: " + string.Join(", ", inactiveAccounts));

        var mappings = (await FinStmtRepo.ListClosingMappingsAsync(cancellationToken).ConfigureAwait(false))
            .Where(x => x.IsActive)
            .ToList();
        var accountsById = balances.ToDictionary(x => x.AccountId, StringComparer.OrdinalIgnoreCase);
        var rolesByAccountId = mappings.ToDictionary(
            x => x.AccountId, x => x.ClosingRole, StringComparer.OrdinalIgnoreCase);

        string? ResolveClosingRole(AccountBalance account)
        {
            var current = account;
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (visited.Add(current.AccountId))
            {
                if (rolesByAccountId.TryGetValue(current.AccountId, out var role))
                    return role;
                if (string.IsNullOrWhiteSpace(current.ParentAccountId) ||
                    !accountsById.TryGetValue(current.ParentAccountId, out var parent))
                    break;
                current = parent;
            }
            return null;
        }

        var missingMappings = activeBalances
            .Where(x => !string.Equals(ResolveClosingRole(x), x.AccountType, StringComparison.OrdinalIgnoreCase))
            .Select(x => $"{x.AccountCode} ({x.AccountType})")
            .ToArray();
        if (missingMappings.Length > 0)
            throw new InvalidOperationException(
                "Assign the matching closing role to every non-zero revenue and expense account before closing the year: " +
                string.Join(", ", missingMappings));

        var incomeSummary = RequireSingleMapping(mappings, "INCOME_SUMMARY");
        var revenueTotal = activeBalances
            .Where(x => x.AccountType == "REVENUE")
            .Sum(x => x.Credit - x.Debit);
        var expenseTotal = activeBalances
            .Where(x => x.AccountType == "EXPENSE")
            .Sum(x => x.Debit - x.Credit);
        var netProfit = revenueTotal - expenseTotal;
        ClosingAccountMapping? retainedEarnings = null;
        if (Math.Abs(netProfit) > 0.0001m)
            retainedEarnings = RequireSingleMapping(mappings, "RETAINED_EARNINGS");

        await ValidateClosingTargetAsync(db, companyKey, incomeSummary.AccountId, isPostgres, cancellationToken).ConfigureAwait(false);
        if (retainedEarnings is not null)
        {
            if (string.Equals(incomeSummary.AccountId, retainedEarnings.AccountId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Income summary and retained earnings must be different accounts.");
            await ValidateClosingTargetAsync(db, companyKey, retainedEarnings.AccountId, isPostgres, cancellationToken).ConfigureAwait(false);
        }

        var lines = new List<JournalLineRequest>();
        decimal summaryDebit = 0m;
        decimal summaryCredit = 0m;

        foreach (var account in activeBalances)
        {
            if (!Guid.TryParse(account.AccountId, out var accountId))
                throw new InvalidOperationException($"Account {account.AccountCode} has an invalid identifier.");

            if (account.AccountType == "REVENUE")
            {
                var balance = account.Credit - account.Debit;
                if (balance > 0.0001m)
                {
                    lines.Add(new JournalLineRequest(accountId, balance, 0m, $"Close revenue {account.AccountCode}"));
                    summaryCredit += balance;
                }
                else if (balance < -0.0001m)
                {
                    lines.Add(new JournalLineRequest(accountId, 0m, -balance, $"Close contra revenue {account.AccountCode}"));
                    summaryDebit += -balance;
                }
            }
            else
            {
                var balance = account.Debit - account.Credit;
                if (balance > 0.0001m)
                {
                    lines.Add(new JournalLineRequest(accountId, 0m, balance, $"Close expense {account.AccountCode}"));
                    summaryDebit += balance;
                }
                else if (balance < -0.0001m)
                {
                    lines.Add(new JournalLineRequest(accountId, -balance, 0m, $"Close contra expense {account.AccountCode}"));
                    summaryCredit += -balance;
                }
            }
        }

        if (!Guid.TryParse(incomeSummary.AccountId, out var summaryAccountId))
            throw new InvalidOperationException("The income summary account has an invalid identifier.");

        if (netProfit > 0.0001m)
        {
            summaryDebit += netProfit;
            lines.Add(new JournalLineRequest(
                retainedEarnings is not null && Guid.TryParse(retainedEarnings.AccountId, out var retainedProfitId)
                    ? retainedProfitId
                    : throw new InvalidOperationException("Retained earnings account has an invalid identifier."),
                0m, netProfit, "Transfer current-year profit to retained earnings"));
        }
        else if (netProfit < -0.0001m)
        {
            summaryCredit += -netProfit;
            lines.Add(new JournalLineRequest(
                retainedEarnings is not null && Guid.TryParse(retainedEarnings.AccountId, out var retainedLossId)
                    ? retainedLossId
                    : throw new InvalidOperationException("Retained earnings account has an invalid identifier."),
                -netProfit, 0m, "Transfer current-year loss to retained earnings"));
        }

        if (summaryDebit > 0.0001m)
            lines.Add(new JournalLineRequest(summaryAccountId, summaryDebit, 0m, "Close income summary"));
        if (summaryCredit > 0.0001m)
            lines.Add(new JournalLineRequest(summaryAccountId, 0m, summaryCredit, "Close income summary"));

        var currencyCode = string.IsNullOrWhiteSpace(company.CurrencyCode) ? "USD" : company.CurrencyCode.Trim().ToUpperInvariant();
        if (currencyCode.Length != 3)
            throw new InvalidOperationException("The company's base currency must be a valid three-letter currency code.");

        var journalConnectionString = isPostgres
            ? connectionString
            : DatabaseRuntime.NormalizeSqliteConnectionString(connectionString);
        var journalService = new JournalService(new JournalRepository(provider, journalConnectionString));
        var entryId = await journalService.CreateDraftAsync(
            companyId,
            endDate,
            $"Fiscal year closing {year.FiscalYear}",
            userId.Trim(),
            lines,
            cancellationToken,
            referenceNumber: closingReference,
            currencyCode: currencyCode,
            exchangeRate: 1m,
            documentNumber: null,
            classificationRequest: new AccountingClassificationRequest(
                AccountingSourceKind.JournalVoucher,
                AccountingTransactionNature.Adjustment)).ConfigureAwait(false);

        await journalService.PostAsync(entryId, userId.Trim(), cancellationToken).ConfigureAwait(false);

        var sourceDocumentNumber = await db.ExecuteScalarAsync<string?>(new CommandDefinition("""
            SELECT source_doc_no
            FROM journal_entries
            WHERE CAST(company_id AS TEXT) = @companyId
              AND CAST(journal_entry_id AS TEXT) = @entryId
              AND status = 1
            """, new { companyId = company.CompanyId, entryId = entryId.ToString("D") },
            cancellationToken: cancellationToken));
        if (string.IsNullOrWhiteSpace(sourceDocumentNumber))
            throw new InvalidOperationException("The posted year-end closing journal has no JV source number.");

        return new YearEndClosingResult(
            true, entryId, sourceDocumentNumber, netProfit,
            activeBalances.Count(x => x.AccountType == "REVENUE"),
            activeBalances.Count(x => x.AccountType == "EXPENSE"));
    }

    private static ClosingAccountMapping RequireSingleMapping(
        IReadOnlyList<ClosingAccountMapping> mappings, string role)
    {
        var matches = mappings.Where(x => string.Equals(x.ClosingRole, role, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count != 1)
            throw new InvalidOperationException(
                $"Exactly one active {role.Replace('_', ' ').ToLowerInvariant()} account must be assigned in the financial classification settings.");
        return matches[0];
    }

    private static async Task ValidateClosingTargetAsync(
        DbConnection db, object companyId, string accountId, bool isPostgres, CancellationToken ct)
    {
        object accountKey = isPostgres ? Guid.Parse(accountId) : accountId;
        var row = await db.QuerySingleOrDefaultAsync<AccountControl>(new CommandDefinition("""
            SELECT account_type AS AccountType,
                   CAST(is_active AS TEXT) IN ('1', 'true') AS IsActive,
                   CAST(is_deleted AS TEXT) IN ('1', 'true') AS IsDeleted,
                   CAST(is_postable AS TEXT) IN ('1', 'true') AS IsPostable
            FROM chart_of_accounts
            WHERE company_id = @companyId AND account_id = @accountId
            """, new { companyId, accountId = accountKey }, cancellationToken: ct));
        if (row is null || row.AccountType != "EQUITY" || !row.IsActive || row.IsDeleted || !row.IsPostable)
            throw new InvalidOperationException("Income summary and retained earnings mappings must point to active, postable equity accounts.");
    }
}
