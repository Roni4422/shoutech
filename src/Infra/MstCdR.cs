using System.Data.Common;
using ShouTech.Domain;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;
using ShouTech.Infra;

namespace ShouTech.Infrastructure;

/// <summary>
/// Provider-neutral MasterCard persistence (SQLite + PostgreSQL), following the
/// ProjectRepository patterns: parameterized SQL only, company scoping on every
/// statement, soft deletes, and single-transaction writes with an
/// in-transaction uniqueness re-check and rollback on failure.
///
/// Ledger bridges (balances / delete guards):
/// - Cost centers are referenced by code in journal_entry_lines.cost_center;
///   only posted journal entries (status = Posted) count toward balances.
/// - Bank balances come from the bank's GL account code, resolved through
///   chart_of_accounts to journal_entry_lines.account_id (posted only).
/// - party_ledger.party_id is THIS party's ledger_id (migration 061): a
///   party resolves to exactly one ledger id through (company, kind, code)
///   against the canonical parties store — never through the code parsed
///   as a number and never through a second party master (sweep C-1/C-2).
/// </summary>
public sealed class MasterCardRepository : IMasterCardRepository
{
    private const int ListLimit = 1000;

    private readonly string _provider;
    private readonly string _connectionString;

    public MasterCardRepository(string provider, string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("A database connection string is required.", nameof(connectionString));
        _provider = NormalizeProvider(provider);
        _connectionString = connectionString;
    }

    private string NotDeleted => _provider == "PostgreSQL" ? "is_deleted = false" : "is_deleted = 0";
    private string DeletedValue => _provider == "PostgreSQL" ? "true" : "1";
    // currencies / sales_reps flags are BOOLEAN on PostgreSQL (the
    // first CREATE TABLE in card.sql wins over the later INTEGER
    // redefinition, verified against a live migrated database).
    private string NowExpr => _provider == "PostgreSQL" ? "now()" : "datetime('now')";

    // Base-currency amounts arrive with migration 062. Databases and
    // fixtures that predate it keep working on the transaction amounts,
    // matching the guard pattern used by the other Infra repositories
    // (GlPosting, JrnRp, PartyLedger).
    private (string Debit, string Credit) JournalBaseExpressions(DbConnection connection)
        => PartyLedger.ColumnExists(connection, null, _provider, "journal_entry_lines", "base_debit")
            ? ("COALESCE(l.base_debit, l.debit)", "COALESCE(l.base_credit, l.credit)")
            : ("l.debit", "l.credit");

    // ------------------------------------------------------------ Cost centers

    public async Task<IReadOnlyList<CostCenter>> GetCostCentersAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT {CostCenterColumns(connection)} FROM cost_centers WHERE company_id = @company AND {NotDeleted} ORDER BY code LIMIT {ListLimit}");
        Add(command, "@company", companyId.Trim());
        var result = new List<CostCenter>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(MapCostCenter(reader));
        return result;
    }

    public async Task<CostCenter?> GetCostCenterByCodeAsync(string companyId, string code, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (string.IsNullOrWhiteSpace(code))
            return null;
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT {CostCenterColumns(connection)} FROM cost_centers WHERE company_id = @company AND code = @code AND {NotDeleted}");
        Add(command, "@company", companyId.Trim());
        Add(command, "@code", code.Trim());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? MapCostCenter(reader) : null;
    }

    public async Task<CostCenter?> GetCostCenterByIdAsync(string companyId, Guid id, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT {CostCenterColumns(connection)} FROM cost_centers WHERE company_id = @company AND id = @id AND {NotDeleted}");
        Add(command, "@company", companyId.Trim());
        Add(command, "@id", FormatGuid(id));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? MapCostCenter(reader) : null;
    }

    public async Task SaveCostCenterAsync(string companyId, CostCenter costCenter, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(costCenter);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureCodeUniqueAsync(connection, transaction, "cost_centers", companyId, costCenter.Code, null, costCenter.Id, "Cost center", cancellationToken).ConfigureAwait(false);
            var level = await ComputeCostCenterLevelAsync(connection, transaction, companyId, costCenter, cancellationToken).ConfigureAwait(false);
            costCenter.Level = level;

            var exists = await ExistsByIdAsync(connection, transaction, "cost_centers", companyId, costCenter.Id, cancellationToken).ConfigureAwait(false);
            await EnsureLinkedAccountsAsync(connection, transaction, companyId, costCenter, exists, cancellationToken).ConfigureAwait(false);
            var accountCols = HasCostCenterAccountColumns(connection, transaction);
            if (!exists)
            {
                await using var insert = CreateCommand(connection, transaction, accountCols
                    ? "INSERT INTO cost_centers (id, company_id, code, name_en, name_ar, parent_id, is_group, level, is_active, notes, expense_account_code, revenue_account_code, created_by) VALUES (@id, @company, @code, @nameEn, @nameAr, @parent, @isGroup, @level, @isActive, @notes, @expenseAccount, @revenueAccount, @user)"
                    : "INSERT INTO cost_centers (id, company_id, code, name_en, name_ar, parent_id, is_group, level, is_active, notes, created_by) VALUES (@id, @company, @code, @nameEn, @nameAr, @parent, @isGroup, @level, @isActive, @notes, @user)");
                BindCostCenter(insert, companyId, costCenter, userId, accountCols);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await using var update = CreateCommand(connection, transaction, accountCols
                    ? $"UPDATE cost_centers SET code = @code, name_en = @nameEn, name_ar = @nameAr, parent_id = @parent, is_group = @isGroup, level = @level, is_active = @isActive, notes = @notes, expense_account_code = @expenseAccount, revenue_account_code = @revenueAccount, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND {NotDeleted}"
                    : $"UPDATE cost_centers SET code = @code, name_en = @nameEn, name_ar = @nameAr, parent_id = @parent, is_group = @isGroup, level = @level, is_active = @isActive, notes = @notes, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND {NotDeleted}");
                BindCostCenter(update, companyId, costCenter, userId, accountCols);
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Cost center could not be updated (missing or deleted).");
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public Task SoftDeleteCostCenterAsync(string companyId, Guid id, string userId, CancellationToken cancellationToken = default)
        => SoftDeleteAsync("cost_centers", "Cost center", companyId, id, userId, cancellationToken);

    public async Task<int> CountCostCenterJournalRefsAsync(string companyId, string code, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (string.IsNullOrWhiteSpace(code))
            return 0;
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await CountCostCenterJournalRefsAsync(connection, null, companyId, code, cancellationToken).ConfigureAwait(false);
    }

    public async Task<LedgerBalance> GetCostCenterBalanceAsync(string companyId, string code, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        var balance = new LedgerBalance();
        if (string.IsNullOrWhiteSpace(code))
            return balance;
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var (debitExpr, creditExpr) = JournalBaseExpressions(connection);
        await using var command = CreateCommand(connection, null,
            $"SELECT COALESCE(SUM({debitExpr}), 0), COALESCE(SUM({creditExpr}), 0) FROM journal_entry_lines l JOIN journal_entries e ON e.journal_entry_id = l.journal_entry_id WHERE e.company_id = @company AND e.status IN (@posted, @reversed) AND l.cost_center = @code");
        Add(command, "@company", companyId.Trim());
        Add(command, "@posted", (int)JournalEntryStatus.Posted);
        Add(command, "@reversed", (int)JournalEntryStatus.Reversed);
        Add(command, "@code", code.Trim());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            balance.Debit = ReadDecimal(reader, 0);
            balance.Credit = ReadDecimal(reader, 1);
        }
        return balance;
    }

    public async Task<IReadOnlyDictionary<string, LedgerBalance>> GetCostCenterBalancesAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        var result = new Dictionary<string, LedgerBalance>(StringComparer.OrdinalIgnoreCase);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var (debitExpr, creditExpr) = JournalBaseExpressions(connection);
        await using var command = CreateCommand(connection, null,
            $"SELECT l.cost_center, COALESCE(SUM({debitExpr}), 0), COALESCE(SUM({creditExpr}), 0) FROM journal_entry_lines l JOIN journal_entries e ON e.journal_entry_id = l.journal_entry_id WHERE e.company_id = @company AND e.status IN (@posted, @reversed) AND l.cost_center IS NOT NULL AND l.cost_center <> '' GROUP BY l.cost_center");
        Add(command, "@company", companyId.Trim());
        Add(command, "@posted", (int)JournalEntryStatus.Posted);
        Add(command, "@reversed", (int)JournalEntryStatus.Reversed);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var code = ReadString(reader, 0);
            if (string.IsNullOrWhiteSpace(code))
                continue;
            result[code] = new LedgerBalance { Debit = ReadDecimal(reader, 1), Credit = ReadDecimal(reader, 2) };
        }
        return result;
    }

    /// <summary>
    /// Validates the parent chain inside the write transaction (parent exists,
    /// belongs to the company, is a group, and creates no cycle) and derives
    /// the stored level: roots are level 1, each child is parent level + 1.
    /// </summary>
    private async Task<int> ComputeCostCenterLevelAsync(DbConnection connection, DbTransaction transaction, string companyId, CostCenter costCenter, CancellationToken cancellationToken)
    {
        if (!costCenter.ParentId.HasValue)
            return 1;
        if (costCenter.ParentId.Value == costCenter.Id)
            throw new InvalidOperationException("A cost center cannot be its own parent.");

        var level = 1;
        var current = costCenter.ParentId;
        var first = true;
        while (current.HasValue)
        {
            if (current.Value == costCenter.Id)
                throw new InvalidOperationException("The cost-center parent chain contains a cycle.");
            level++;
            if (level > 64)
                throw new InvalidOperationException("The cost-center tree is too deep.");

            Guid? parentOfCurrent;
            bool isGroup;
            await using (var cmd = CreateCommand(connection, transaction,
                $"SELECT parent_id, is_group FROM cost_centers WHERE company_id = @company AND id = @id AND {NotDeleted}"))
            {
                Add(cmd, "@company", companyId.Trim());
                Add(cmd, "@id", FormatGuid(current.Value));
                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    throw new InvalidOperationException("The parent cost center was not found for this company.");
                parentOfCurrent = ReadNullableGuid(reader, 0);
                isGroup = ReadBool(reader, 1);
            }
            if (first && !isGroup)
                throw new InvalidOperationException("Only a group cost center can be a parent.");
            first = false;
            current = parentOfCurrent;
        }
        return level;
    }

    private async Task<int> CountCostCenterJournalRefsAsync(DbConnection connection, DbTransaction? transaction, string companyId, string code, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction,
            "SELECT COUNT(*) FROM journal_entry_lines l JOIN journal_entries e ON e.journal_entry_id = l.journal_entry_id WHERE e.company_id = @company AND l.cost_center = @code");
        Add(command, "@company", companyId.Trim());
        Add(command, "@code", code.Trim());
        return (int)Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    private void BindCostCenter(DbCommand command, string companyId, CostCenter costCenter, string userId, bool accountCols = false)
    {
        Add(command, "@id", FormatGuid(costCenter.Id));
        Add(command, "@company", companyId.Trim());
        Add(command, "@code", costCenter.Code.Trim());
        Add(command, "@nameEn", costCenter.NameEn.Trim());
        Add(command, "@nameAr", (object?)NullIfBlank(costCenter.NameAr) ?? DBNull.Value);
        Add(command, "@parent", (object?)FormatNullableGuid(costCenter.ParentId) ?? DBNull.Value);
        Add(command, "@isGroup", DbBool(costCenter.IsGroup));
        Add(command, "@level", costCenter.Level);
        Add(command, "@isActive", DbBool(costCenter.IsActive));
        Add(command, "@notes", (object?)NullIfBlank(costCenter.Notes) ?? DBNull.Value);
        if (accountCols)
        {
            Add(command, "@expenseAccount", (object?)NullIfBlank(costCenter.ExpenseAccountCode) ?? DBNull.Value);
            Add(command, "@revenueAccount", (object?)NullIfBlank(costCenter.RevenueAccountCode) ?? DBNull.Value);
        }
        Add(command, "@user", userId);
    }

    private bool HasCostCenterAccountColumns(DbConnection connection, DbTransaction? transaction)
        => PartyLedger.ColumnExists(connection, transaction, _provider, "cost_centers", "expense_account_code")
           && PartyLedger.ColumnExists(connection, transaction, _provider, "cost_centers", "revenue_account_code");

    private string CostCenterColumns(DbConnection connection)
        => HasCostCenterAccountColumns(connection, null)
            ? "id, code, name_en, name_ar, parent_id, is_group, level, is_active, notes, expense_account_code, revenue_account_code"
            : "id, code, name_en, name_ar, parent_id, is_group, level, is_active, notes, NULL, NULL";

    // Creating a (non-group) cost center creates its expense and revenue
    // accounts in the chart of accounts and links them (Man 2026-12-25).
    // The center stays the analytic dimension on journal lines
    // (Al-Ameen/Odoo/ERPNext model); the linked accounts are postable,
    // require the center, and follow its name/active state. Existing
    // links are kept stable across renames; a code collision with an
    // unrelated account gets a numeric suffix instead of stealing it.
    private async Task EnsureLinkedAccountsAsync(DbConnection connection, DbTransaction transaction,
        string companyId, CostCenter center, bool exists, CancellationToken ct)
    {
        if (center.IsGroup || !PartyLedger.TableExists(connection, transaction, _provider, "chart_of_accounts"))
            return;
        if (exists && HasCostCenterAccountColumns(connection, transaction)
            && string.IsNullOrWhiteSpace(center.ExpenseAccountCode)
            && string.IsNullOrWhiteSpace(center.RevenueAccountCode))
        {
            await using var load = CreateCommand(connection, transaction,
                "SELECT expense_account_code, revenue_account_code FROM cost_centers WHERE company_id = @company AND id = @id");
            Add(load, "@company", companyId.Trim());
            Add(load, "@id", FormatGuid(center.Id));
            await using var reader = await load.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                center.ExpenseAccountCode = ReadString(reader, 0);
                center.RevenueAccountCode = ReadString(reader, 1);
            }
        }
        var chartCompany = await ResolveChartCompanyAsync(connection, transaction, companyId, ct).ConfigureAwait(false);
        center.ExpenseAccountCode = await EnsureLinkedAccountAsync(connection, transaction, chartCompany, center,
            "EXPENSE", "CCEXP-", "Cost center expenses", center.ExpenseAccountCode, ct).ConfigureAwait(false);
        center.RevenueAccountCode = await EnsureLinkedAccountAsync(connection, transaction, chartCompany, center,
            "REVENUE", "CCREV-", "Cost center revenue", center.RevenueAccountCode, ct).ConfigureAwait(false);
    }

    private async Task<string> ResolveChartCompanyAsync(DbConnection connection, DbTransaction transaction, string companyId, CancellationToken ct)
    {
        if (!PartyLedger.TableExists(connection, transaction, _provider, "companies"))
            return companyId.Trim();
        await using var cmd = CreateCommand(connection, transaction,
            "SELECT company_id FROM companies WHERE company_code = @code");
        Add(cmd, "@code", companyId.Trim());
        var value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value is null or DBNull ? companyId.Trim() : Convert.ToString(value, CultureInfo.InvariantCulture)!;
    }

    private async Task<string> EnsureLinkedAccountAsync(DbConnection connection, DbTransaction transaction,
        string chartCompany, CostCenter center, string accountType, string prefix, string label,
        string? existingCode, CancellationToken ct)
    {
        var nameEn = $"{label} - {center.NameEn.Trim()}";
        var nameAr = string.IsNullOrWhiteSpace(center.NameAr) ? nameEn : center.NameAr.Trim();
        if (!string.IsNullOrWhiteSpace(existingCode))
        {
            await using var update = CreateCommand(connection, transaction,
                $"UPDATE chart_of_accounts SET account_name = @name, is_active = @active WHERE company_id = @company AND account_code = @code AND {NotDeleted}");
            Add(update, "@name", nameEn);
            Add(update, "@active", DbBool(center.IsActive));
            Add(update, "@company", chartCompany);
            Add(update, "@code", existingCode.Trim());
            if (await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1)
            {
                await SetLinkedAccountExtrasAsync(connection, transaction, chartCompany, existingCode.Trim(), nameAr, ct).ConfigureAwait(false);
                return existingCode.Trim();
            }
        }
        var baseCode = prefix + center.Code.Trim();
        var code = baseCode;
        for (var suffix = 2; ; suffix++)
        {
            await using var probe = CreateCommand(connection, transaction,
                "SELECT COUNT(*) FROM chart_of_accounts WHERE company_id = @company AND account_code = @code");
            Add(probe, "@company", chartCompany);
            Add(probe, "@code", code);
            if (Convert.ToInt64(await probe.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture) == 0)
                break;
            code = $"{baseCode}-{suffix}";
        }
        string? parentId = null;
        await using (var parent = CreateCommand(connection, transaction,
            $"SELECT CAST(account_id AS TEXT) FROM chart_of_accounts WHERE company_id = @company AND account_type = @type AND is_postable = {(_provider == "PostgreSQL" ? "false" : "0")} AND {NotDeleted} ORDER BY LENGTH(account_code), account_code LIMIT 1"))
        {
            Add(parent, "@company", chartCompany);
            Add(parent, "@type", accountType);
            var value = await parent.ExecuteScalarAsync(ct).ConfigureAwait(false);
            parentId = value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
        }
        await using var insert = CreateCommand(connection, transaction,
            "INSERT INTO chart_of_accounts (account_id, company_id, account_code, account_name, account_type, parent_account_id, is_postable, is_active, is_deleted) VALUES (@id, @company, @code, @name, @type, @parent, @postable, @active, @deleted)");
        Add(insert, "@id", FormatGuid(Guid.NewGuid()));
        Add(insert, "@company", chartCompany);
        Add(insert, "@code", code);
        Add(insert, "@name", nameEn);
        Add(insert, "@type", accountType);
        Add(insert, "@parent", (object?)parentId ?? DBNull.Value);
        Add(insert, "@postable", DbBool(true));
        Add(insert, "@active", DbBool(center.IsActive));
        Add(insert, "@deleted", DbBool(false));
        await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        await SetLinkedAccountExtrasAsync(connection, transaction, chartCompany, code, nameAr, ct).ConfigureAwait(false);
        return code;
    }

    private async Task SetLinkedAccountExtrasAsync(DbConnection connection, DbTransaction transaction,
        string chartCompany, string code, string nameAr, CancellationToken ct)
    {
        var sets = new List<string>();
        if (PartyLedger.ColumnExists(connection, transaction, _provider, "chart_of_accounts", "name_ar"))
            sets.Add("name_ar = @nameAr");
        if (PartyLedger.ColumnExists(connection, transaction, _provider, "chart_of_accounts", "cost_center_mode"))
            sets.Add("cost_center_mode = 'Required'");
        if (PartyLedger.ColumnExists(connection, transaction, _provider, "chart_of_accounts", "cost_required"))
            sets.Add($"cost_required = {(_provider == "PostgreSQL" ? "true" : "1")}");
        if (sets.Count == 0)
            return;
        await using var cmd = CreateCommand(connection, transaction,
            $"UPDATE chart_of_accounts SET {string.Join(", ", sets)} WHERE company_id = @company AND account_code = @code");
        if (sets[0].StartsWith("name_ar", StringComparison.Ordinal))
            Add(cmd, "@nameAr", nameAr);
        Add(cmd, "@company", chartCompany);
        Add(cmd, "@code", code);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static CostCenter MapCostCenter(DbDataReader reader) => new()
    {
        Id = ReadGuid(reader, 0),
        Code = ReadString(reader, 1) ?? string.Empty,
        NameEn = ReadString(reader, 2) ?? string.Empty,
        NameAr = ReadString(reader, 3),
        ParentId = ReadNullableGuid(reader, 4),
        IsGroup = ReadBool(reader, 5),
        Level = ReadInt(reader, 6),
        IsActive = ReadBool(reader, 7),
        Notes = ReadString(reader, 8),
        ExpenseAccountCode = ReadString(reader, 9),
        RevenueAccountCode = ReadString(reader, 10)
    };

    // ------------------------------------------------- Cost center allocations

    public async Task<IReadOnlyList<CostCenterAllocation>> GetAllocationsAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var result = new List<CostCenterAllocation>();
        await using (var command = CreateCommand(connection, null,
            $"SELECT id, main_cost_center_id, valid_from, is_active FROM cost_center_allocations WHERE company_id = @company AND {NotDeleted} ORDER BY valid_from DESC LIMIT {ListLimit}"))
        {
            Add(command, "@company", companyId.Trim());
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                result.Add(new CostCenterAllocation
                {
                    Id = ReadGuid(reader, 0),
                    MainCostCenterId = ReadGuid(reader, 1),
                    ValidFrom = ReadDate(reader, 2) ?? DateOnly.FromDateTime(AppClock.Today),
                    IsActive = ReadBool(reader, 3)
                });
            }
        }
        foreach (var allocation in result)
        {
            await using var lines = CreateCommand(connection, null,
                "SELECT id, allocation_id, cost_center_id, percentage FROM cost_center_allocation_lines WHERE allocation_id = @allocation ORDER BY percentage DESC");
            Add(lines, "@allocation", FormatGuid(allocation.Id));
            await using var reader = await lines.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                allocation.Lines.Add(new CostCenterAllocationLine
                {
                    Id = ReadGuid(reader, 0),
                    AllocationId = ReadGuid(reader, 1),
                    CostCenterId = ReadGuid(reader, 2),
                    Percentage = ReadDecimal(reader, 3)
                });
            }
        }
        return result;
    }

    public async Task SaveAllocationAsync(string companyId, CostCenterAllocation allocation, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(allocation);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!await ExistsByIdAsync(connection, transaction, "cost_centers", companyId, allocation.MainCostCenterId, cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException("The allocation's main cost center was not found for this company.");
            foreach (var line in allocation.Lines)
            {
                if (!await ExistsByIdAsync(connection, transaction, "cost_centers", companyId, line.CostCenterId, cancellationToken).ConfigureAwait(false))
                    throw new InvalidOperationException("An allocation line references a cost center that was not found for this company.");
            }

            var exists = await ExistsByIdAsync(connection, transaction, "cost_center_allocations", companyId, allocation.Id, cancellationToken).ConfigureAwait(false);
            if (!exists)
            {
                await using var insert = CreateCommand(connection, transaction,
                    "INSERT INTO cost_center_allocations (id, company_id, main_cost_center_id, valid_from, is_active, created_by) VALUES (@id, @company, @main, @validFrom, @isActive, @user)");
                Add(insert, "@id", FormatGuid(allocation.Id));
                Add(insert, "@company", companyId.Trim());
                Add(insert, "@main", FormatGuid(allocation.MainCostCenterId));
                Add(insert, "@validFrom", FormatDate(allocation.ValidFrom));
                Add(insert, "@isActive", DbBool(allocation.IsActive));
                Add(insert, "@user", userId);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await using var update = CreateCommand(connection, transaction,
                    $"UPDATE cost_center_allocations SET main_cost_center_id = @main, valid_from = @validFrom, is_active = @isActive, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND {NotDeleted}");
                Add(update, "@id", FormatGuid(allocation.Id));
                Add(update, "@company", companyId.Trim());
                Add(update, "@main", FormatGuid(allocation.MainCostCenterId));
                Add(update, "@validFrom", FormatDate(allocation.ValidFrom));
                Add(update, "@isActive", DbBool(allocation.IsActive));
                Add(update, "@user", userId);
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Allocation could not be updated (missing or deleted).");
            }

            // Lines are child rows without their own lifecycle: replace them
            // wholesale inside the same transaction.
            await using (var clear = CreateCommand(connection, transaction,
                "DELETE FROM cost_center_allocation_lines WHERE allocation_id = @allocation"))
            {
                Add(clear, "@allocation", FormatGuid(allocation.Id));
                await clear.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            foreach (var line in allocation.Lines)
            {
                if (line.Id == Guid.Empty)
                    line.Id = Guid.NewGuid();
                line.AllocationId = allocation.Id;
                await using var insertLine = CreateCommand(connection, transaction,
                    "INSERT INTO cost_center_allocation_lines (id, allocation_id, cost_center_id, percentage) VALUES (@id, @allocation, @center, @pct)");
                Add(insertLine, "@id", FormatGuid(line.Id));
                Add(insertLine, "@allocation", FormatGuid(allocation.Id));
                Add(insertLine, "@center", FormatGuid(line.CostCenterId));
                Add(insertLine, "@pct", line.Percentage);
                await insertLine.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public Task SoftDeleteAllocationAsync(string companyId, Guid id, string userId, CancellationToken cancellationToken = default)
        => SoftDeleteAsync("cost_center_allocations", "Allocation", companyId, id, userId, cancellationToken);

    // ------------------------------------------------------------------- Banks

    public async Task<IReadOnlyList<Bank>> GetBanksAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT id, code, name_en, name_ar, branch_name, account_no, iban, currency_code, gl_account_code, is_active, notes FROM banks WHERE company_id = @company AND {NotDeleted} ORDER BY code LIMIT {ListLimit}");
        Add(command, "@company", companyId.Trim());
        var result = new List<Bank>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(MapBank(reader));
        return result;
    }

    public async Task<Bank?> GetBankByCodeAsync(string companyId, string code, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (string.IsNullOrWhiteSpace(code))
            return null;
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT id, code, name_en, name_ar, branch_name, account_no, iban, currency_code, gl_account_code, is_active, notes FROM banks WHERE company_id = @company AND code = @code AND {NotDeleted}");
        Add(command, "@company", companyId.Trim());
        Add(command, "@code", code.Trim());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? MapBank(reader) : null;
    }

    public async Task SaveBankAsync(string companyId, Bank bank, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(bank);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureCodeUniqueAsync(connection, transaction, "banks", companyId, bank.Code, null, bank.Id, "Bank", cancellationToken).ConfigureAwait(false);
            // GL account and currency are references, not free text: a
            // nonexistent GL account would silently read a 0.00 balance.
            if (!string.IsNullOrWhiteSpace(bank.GlAccountCode))
            {
                await using var glCheck = CreateCommand(connection, transaction,
                    "SELECT COUNT(*) FROM chart_of_accounts WHERE company_id = @company AND account_code = @gl AND is_deleted = FALSE");
                Add(glCheck, "@company", companyId.Trim());
                Add(glCheck, "@gl", bank.GlAccountCode.Trim());
                if (Convert.ToInt64(await glCheck.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) == 0)
                    throw new InvalidOperationException($"GL account '{bank.GlAccountCode.Trim()}' does not exist in the chart of accounts.");
            }
            if (!string.IsNullOrWhiteSpace(bank.CurrencyCode))
            {
                await using var curCheck = CreateCommand(connection, transaction,
                    "SELECT COUNT(*) FROM currencies WHERE company_id = @company AND code = @cur AND is_deleted = FALSE");
                Add(curCheck, "@company", companyId.Trim());
                Add(curCheck, "@cur", bank.CurrencyCode.Trim());
                if (Convert.ToInt64(await curCheck.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) == 0)
                    throw new InvalidOperationException($"Currency '{bank.CurrencyCode.Trim()}' does not exist.");
            }
            var exists = await ExistsByIdAsync(connection, transaction, "banks", companyId, bank.Id, cancellationToken).ConfigureAwait(false);
            if (!exists)
            {
                await using var insert = CreateCommand(connection, transaction,
                    "INSERT INTO banks (id, company_id, code, name_en, name_ar, branch_name, account_no, iban, currency_code, gl_account_code, is_active, notes, created_by) VALUES (@id, @company, @code, @nameEn, @nameAr, @branch, @accountNo, @iban, @currency, @gl, @isActive, @notes, @user)");
                BindBank(insert, companyId, bank, userId);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await using var update = CreateCommand(connection, transaction,
                    $"UPDATE banks SET code = @code, name_en = @nameEn, name_ar = @nameAr, branch_name = @branch, account_no = @accountNo, iban = @iban, currency_code = @currency, gl_account_code = @gl, is_active = @isActive, notes = @notes, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND {NotDeleted}");
                BindBank(update, companyId, bank, userId);
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Bank could not be updated (missing or deleted).");
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public Task SoftDeleteBankAsync(string companyId, Guid id, string userId, CancellationToken cancellationToken = default)
        => SoftDeleteAsync("banks", "Bank", companyId, id, userId, cancellationToken);

    public async Task<LedgerBalance> GetBankBalanceAsync(string companyId, string glAccountCode, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        var balance = new LedgerBalance();
        if (string.IsNullOrWhiteSpace(glAccountCode))
            return balance;
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var (debitExpr, creditExpr) = JournalBaseExpressions(connection);
        await using var command = CreateCommand(connection, null,
            $"SELECT COALESCE(SUM({debitExpr}), 0), COALESCE(SUM({creditExpr}), 0) FROM journal_entry_lines l JOIN journal_entries e ON e.journal_entry_id = l.journal_entry_id JOIN chart_of_accounts a ON a.account_id = l.account_id AND a.company_id = e.company_id WHERE e.company_id = @company AND e.status IN (@posted, @reversed) AND a.account_code = @gl");
        Add(command, "@company", companyId.Trim());
        Add(command, "@posted", (int)JournalEntryStatus.Posted);
        Add(command, "@reversed", (int)JournalEntryStatus.Reversed);
        Add(command, "@gl", glAccountCode.Trim());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            balance.Debit = ReadDecimal(reader, 0);
            balance.Credit = ReadDecimal(reader, 1);
        }
        return balance;
    }

    private void BindBank(DbCommand command, string companyId, Bank bank, string userId)
    {
        Add(command, "@id", FormatGuid(bank.Id));
        Add(command, "@company", companyId.Trim());
        Add(command, "@code", bank.Code.Trim());
        Add(command, "@nameEn", bank.NameEn.Trim());
        Add(command, "@nameAr", (object?)NullIfBlank(bank.NameAr) ?? DBNull.Value);
        Add(command, "@branch", (object?)NullIfBlank(bank.BranchName) ?? DBNull.Value);
        Add(command, "@accountNo", (object?)NullIfBlank(bank.AccountNo) ?? DBNull.Value);
        Add(command, "@iban", (object?)NullIfBlank(bank.Iban) ?? DBNull.Value);
        Add(command, "@currency", CoCur.Normalize(bank.CurrencyCode));
        Add(command, "@gl", (object?)NullIfBlank(bank.GlAccountCode) ?? DBNull.Value);
        Add(command, "@isActive", DbBool(bank.IsActive));
        Add(command, "@notes", (object?)NullIfBlank(bank.Notes) ?? DBNull.Value);
        Add(command, "@user", userId);
    }

    private static Bank MapBank(DbDataReader reader) => new()
    {
        Id = ReadGuid(reader, 0),
        Code = ReadString(reader, 1) ?? string.Empty,
        NameEn = ReadString(reader, 2) ?? string.Empty,
        NameAr = ReadString(reader, 3),
        BranchName = ReadString(reader, 4),
        AccountNo = ReadString(reader, 5),
        Iban = ReadString(reader, 6),
        CurrencyCode = ReadString(reader, 7) ?? string.Empty,
        GlAccountCode = ReadString(reader, 8),
        IsActive = ReadBool(reader, 9),
        Notes = ReadString(reader, 10)
    };

    // -------------------------------------------------------------- Currencies

    public async Task<IReadOnlyList<Currency>> GetCurrenciesAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT id, code, name_en, name_ar, symbol, fraction_name, is_active FROM currencies WHERE company_id = @company AND {NotDeleted} ORDER BY code LIMIT {ListLimit}");
        Add(command, "@company", companyId.Trim());
        var result = new List<Currency>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(MapCurrency(reader));
        return result;
    }

    public async Task<Currency?> GetCurrencyByCodeAsync(string companyId, string code, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (string.IsNullOrWhiteSpace(code))
            return null;
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT id, code, name_en, name_ar, symbol, fraction_name, is_active FROM currencies WHERE company_id = @company AND code = @code AND {NotDeleted}");
        Add(command, "@company", companyId.Trim());
        Add(command, "@code", code.Trim().ToUpperInvariant());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? MapCurrency(reader) : null;
    }

    public async Task SaveCurrencyAsync(string companyId, Currency currency, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(currency);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureCodeUniqueAsync(connection, transaction, "currencies", companyId, currency.Code.Trim().ToUpperInvariant(), null, currency.Id, "Currency", cancellationToken).ConfigureAwait(false);
            var exists = await ExistsByIdAsync(connection, transaction, "currencies", companyId, currency.Id, cancellationToken).ConfigureAwait(false);
            if (!exists)
            {
                await using var insert = CreateCommand(connection, transaction,
                    "INSERT INTO currencies (id, company_id, code, name_en, name_ar, symbol, fraction_name, is_active, created_by) VALUES (@id, @company, @code, @nameEn, @nameAr, @symbol, @fraction, @isActive, @user)");
                BindCurrency(insert, companyId, currency, userId);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await using var update = CreateCommand(connection, transaction,
                    $"UPDATE currencies SET code = @code, name_en = @nameEn, name_ar = @nameAr, symbol = @symbol, fraction_name = @fraction, is_active = @isActive, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND {NotDeleted}");
                BindCurrency(update, companyId, currency, userId);
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Currency could not be updated (missing or deleted).");
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public Task SoftDeleteCurrencyAsync(string companyId, Guid id, string userId, CancellationToken cancellationToken = default)
        => SoftDeleteAsync("currencies", "Currency", companyId, id, userId, cancellationToken);

    public async Task<IReadOnlyList<CurrencyRate>> GetRatesAsync(string companyId, string currencyCode, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        var result = new List<CurrencyRate>();
        if (string.IsNullOrWhiteSpace(currencyCode))
            return result;
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT id, currency_code, rate_date, rate, min_rate, max_rate FROM currency_rates WHERE company_id = @company AND currency_code = @code ORDER BY rate_date DESC LIMIT {ListLimit}");
        Add(command, "@company", companyId.Trim());
        Add(command, "@code", currencyCode.Trim().ToUpperInvariant());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new CurrencyRate
            {
                Id = ReadGuid(reader, 0),
                CurrencyCode = ReadString(reader, 1) ?? string.Empty,
                RateDate = ReadDate(reader, 2) ?? DateOnly.FromDateTime(AppClock.Today),
                Rate = ReadDecimal(reader, 3),
                MinRate = ReadNullableDecimal(reader, 4),
                MaxRate = ReadNullableDecimal(reader, 5)
            });
        }
        return result;
    }

    public async Task SaveRateAsync(string companyId, CurrencyRate rate, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(rate);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // The currency card must exist and be live for this company.
            await using (var check = CreateCommand(connection, transaction,
                $"SELECT COUNT(*) FROM currencies WHERE company_id = @company AND code = @code AND {NotDeleted}"))
            {
                Add(check, "@company", companyId.Trim());
                Add(check, "@code", rate.CurrencyCode.Trim().ToUpperInvariant());
                if (Convert.ToInt64(await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) != 1)
                    throw new InvalidOperationException($"Currency '{rate.CurrencyCode.Trim()}' was not found for this company.");
            }

            // One rate row per currency per day: re-saving a date updates it.
            Guid? existingId = null;
            await using (var find = CreateCommand(connection, transaction,
                "SELECT id FROM currency_rates WHERE company_id = @company AND currency_code = @code AND rate_date = @date"))
            {
                Add(find, "@company", companyId.Trim());
                Add(find, "@code", rate.CurrencyCode.Trim().ToUpperInvariant());
                Add(find, "@date", FormatDate(rate.RateDate));
                var value = await find.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                if (value is not null and not DBNull)
                    existingId = value is Guid g ? g : Guid.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!);
            }

            if (existingId.HasValue)
            {
                rate.Id = existingId.Value;
                await using var update = CreateCommand(connection, transaction,
                    $"UPDATE currency_rates SET rate = @rate, min_rate = @min, max_rate = @max, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id");
                Add(update, "@company", companyId.Trim());
                Add(update, "@id", FormatGuid(rate.Id));
                Add(update, "@rate", rate.Rate);
                Add(update, "@min", (object?)rate.MinRate ?? DBNull.Value);
                Add(update, "@max", (object?)rate.MaxRate ?? DBNull.Value);
                Add(update, "@user", userId);
                await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                if (rate.Id == Guid.Empty)
                    rate.Id = Guid.NewGuid();
                await using var insert = CreateCommand(connection, transaction,
                    "INSERT INTO currency_rates (id, company_id, currency_code, rate_date, rate, min_rate, max_rate, created_by) VALUES (@id, @company, @code, @date, @rate, @min, @max, @user)");
                Add(insert, "@id", FormatGuid(rate.Id));
                Add(insert, "@company", companyId.Trim());
                Add(insert, "@code", rate.CurrencyCode.Trim().ToUpperInvariant());
                Add(insert, "@date", FormatDate(rate.RateDate));
                Add(insert, "@rate", rate.Rate);
                Add(insert, "@min", (object?)rate.MinRate ?? DBNull.Value);
                Add(insert, "@max", (object?)rate.MaxRate ?? DBNull.Value);
                Add(insert, "@user", userId);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private void BindCurrency(DbCommand command, string companyId, Currency currency, string userId)
    {
        Add(command, "@id", FormatGuid(currency.Id));
        Add(command, "@company", companyId.Trim());
        Add(command, "@code", currency.Code.Trim().ToUpperInvariant());
        Add(command, "@nameEn", currency.NameEn.Trim());
        Add(command, "@nameAr", (object?)NullIfBlank(currency.NameAr) ?? DBNull.Value);
        Add(command, "@symbol", (object?)NullIfBlank(currency.Symbol) ?? DBNull.Value);
        Add(command, "@fraction", (object?)NullIfBlank(currency.FractionName) ?? DBNull.Value);
        Add(command, "@isActive", DbBool(currency.IsActive));
        Add(command, "@user", userId);
    }

    private static Currency MapCurrency(DbDataReader reader) => new()
    {
        Id = ReadGuid(reader, 0),
        Code = ReadString(reader, 1) ?? string.Empty,
        NameEn = ReadString(reader, 2) ?? string.Empty,
        NameAr = ReadString(reader, 3),
        Symbol = ReadString(reader, 4),
        FractionName = ReadString(reader, 5),
        IsActive = ReadBool(reader, 6)
    };

    // ----------------------------------------------------------------- Parties

    private const string PartyColumns = "id, kind, code, name_en, name_ar, party_group_id, tax_no, commercial_reg_no, credit_limit, credit_days, price_tier, gl_account_code, phone, mobile, email, address, is_active, notes, ledger_id, default_currency, risk_class, is_blacklisted, blacklist_reason, blacklisted_at, blacklisted_by, opening_balance_amount, opening_balance_date, opening_journal_id";

    public async Task<IReadOnlyList<Party>> GetPartiesAsync(string companyId, string? kind = null, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var sql = $"SELECT {PartyColumns} FROM parties WHERE company_id = @company AND {NotDeleted}";
        if (!string.IsNullOrWhiteSpace(kind))
            sql += " AND kind = @kind";
        sql += $" ORDER BY kind, code LIMIT {ListLimit}";
        await using var command = CreateCommand(connection, null, sql);
        Add(command, "@company", companyId.Trim());
        if (!string.IsNullOrWhiteSpace(kind))
            Add(command, "@kind", kind.Trim().ToUpperInvariant());
        var result = new List<Party>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(MapParty(reader));
        return result;
    }

    public async Task<Party?> GetPartyByCodeAsync(string companyId, string kind, string code, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(kind))
            return null;
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT {PartyColumns} FROM parties WHERE company_id = @company AND kind = @kind AND code = @code AND {NotDeleted}");
        Add(command, "@company", companyId.Trim());
        Add(command, "@kind", kind.Trim().ToUpperInvariant());
        Add(command, "@code", code.Trim());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? MapParty(reader) : null;
    }

    public async Task<IReadOnlyList<Party>> SearchPartiesAsync(string companyId, string? kind, string query, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var queryTokens = SrchTok.Tokens(query);
        var sql = $"SELECT {PartyColumns} FROM parties WHERE company_id = @company AND {NotDeleted}";
        if (!string.IsNullOrWhiteSpace(kind))
            sql += " AND kind = @kind";
        if (queryTokens.Count > 0)
        {
            // Search every useful party-card identity field, plus its active
            // contacts, addresses, and branches. Child rows are company-scoped
            // and soft-delete aware so stale/deleted details never create hits.
            var like = _provider == "PostgreSQL" ? "ILIKE" : "LIKE";
            var childNotDeleted = _provider == "PostgreSQL" ? "is_deleted = false" : "is_deleted = 0";
            var partyPredicate = $"""
                 (
                    code {like} @q ESCAPE '\'
                    OR name_en {like} @q ESCAPE '\'
                    OR name_ar {like} @q ESCAPE '\'
                    OR tax_no {like} @q ESCAPE '\'
                    OR commercial_reg_no {like} @q ESCAPE '\'
                    OR phone {like} @q ESCAPE '\'
                    OR mobile {like} @q ESCAPE '\'
                    OR email {like} @q ESCAPE '\'
                    OR address {like} @q ESCAPE '\'
                    OR notes {like} @q ESCAPE '\'
                    OR CAST(id AS TEXT) {like} @q ESCAPE '\'
                    OR CAST(party_group_id AS TEXT) {like} @q ESCAPE '\'
                    OR CAST(is_blacklisted AS TEXT) {like} @q ESCAPE '\'
                    OR CAST(blacklisted_at AS TEXT) {like} @q ESCAPE '\'
                    OR CAST(opening_balance_amount AS TEXT) {like} @q ESCAPE '\'
                    OR CAST(ledger_id AS TEXT) {like} @q ESCAPE '\'
                    OR CAST(credit_limit AS TEXT) {like} @q ESCAPE '\'
                    OR CAST(credit_days AS TEXT) {like} @q ESCAPE '\'
                    OR price_tier {like} @q ESCAPE '\'
                    OR gl_account_code {like} @q ESCAPE '\'
                    OR default_currency {like} @q ESCAPE '\'
                    OR risk_class {like} @q ESCAPE '\'
                    OR blacklist_reason {like} @q ESCAPE '\'
                    OR blacklisted_by {like} @q ESCAPE '\'
                    OR opening_balance_date {like} @q ESCAPE '\'
                    OR opening_journal_id {like} @q ESCAPE '\'
                    OR EXISTS (
                        SELECT 1 FROM party_contacts pc
                        WHERE pc.company_id = parties.company_id
                          AND pc.party_id = parties.id
                          AND pc.{childNotDeleted}
                          AND (pc.name {like} @q ESCAPE '\'
                            OR pc.role {like} @q ESCAPE '\'
                            OR pc.phone {like} @q ESCAPE '\'
                            OR pc.mobile {like} @q ESCAPE '\'
                            OR pc.email {like} @q ESCAPE '\'
                            OR pc.notes {like} @q ESCAPE '\')
                    )
                    OR EXISTS (
                        SELECT 1 FROM party_addresses pa
                        WHERE pa.company_id = parties.company_id
                          AND pa.party_id = parties.id
                          AND pa.{childNotDeleted}
                          AND (pa.kind {like} @q ESCAPE '\'
                            OR pa.city {like} @q ESCAPE '\'
                            OR pa.country {like} @q ESCAPE '\'
                            OR pa.postal_code {like} @q ESCAPE '\'
                            OR pa.address {like} @q ESCAPE '\'
                            OR pa.building_no {like} @q ESCAPE '\'
                            OR pa.district {like} @q ESCAPE '\'
                            OR pa.notes {like} @q ESCAPE '\')
                    )
                    OR EXISTS (
                        SELECT 1 FROM party_branches pb
                        WHERE pb.company_id = parties.company_id
                          AND pb.party_id = parties.id
                          AND pb.{childNotDeleted}
                          AND (pb.name {like} @q ESCAPE '\'
                            OR pb.address {like} @q ESCAPE '\'
                            OR pb.phone {like} @q ESCAPE '\'
                            OR pb.notes {like} @q ESCAPE '\')
                    )
                 )
                """;
            var digits = new string(query.Where(char.IsDigit).ToArray());
            if (digits.Length >= 3 && queryTokens.Count == 1)
            {
                partyPredicate = partyPredicate.Replace(
                    $"OR phone {like} @q ESCAPE '\\'",
                    $"OR phone {like} @q ESCAPE '\\' OR REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(phone, ' ', ''), '-', ''), '+', ''), '(', ''), ')', ''), '.', '') LIKE @digits ESCAPE '\\'");
                partyPredicate = partyPredicate.Replace(
                    $"OR mobile {like} @q ESCAPE '\\'",
                    $"OR mobile {like} @q ESCAPE '\\' OR REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(mobile, ' ', ''), '-', ''), '+', ''), '(', ''), ')', ''), '.', '') LIKE @digits ESCAPE '\\'");
                partyPredicate = partyPredicate.Replace(
                    $"OR pc.phone {like} @q ESCAPE '\\'",
                    $"OR pc.phone {like} @q ESCAPE '\\' OR REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(pc.phone, ' ', ''), '-', ''), '+', ''), '(', ''), ')', ''), '.', '') LIKE @digits");
                partyPredicate = partyPredicate.Replace(
                    $"OR pc.mobile {like} @q ESCAPE '\\'",
                    $"OR pc.mobile {like} @q ESCAPE '\\' OR REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(pc.mobile, ' ', ''), '-', ''), '+', ''), '(', ''), ')', ''), '.', '') LIKE @digits");
                partyPredicate = partyPredicate.Replace(
                    $"OR pb.phone {like} @q ESCAPE '\\'",
                    $"OR pb.phone {like} @q ESCAPE '\\' OR REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(pb.phone, ' ', ''), '-', ''), '+', ''), '(', ''), ')', ''), '.', '') LIKE @digits");
            }
            // Multi-part search: every typed part must match some
            // field, in any order, digits folded to Western.
            // Transliteration aliases («كي نت» = KNET) search as an
            // alternative token set so either stored form matches.
            var canonicalTokens = SrchTok.CanonicalTokens(query);
            var hasAlias = !canonicalTokens.SequenceEqual(queryTokens);
            if (!hasAlias)
            {
                for (var i = 0; i < queryTokens.Count; i++)
                    sql += " AND " + partyPredicate.Replace("@q", $"@q{i}");
            }
            else
            {
                sql += " AND ((";
                for (var i = 0; i < queryTokens.Count; i++)
                    sql += (i > 0 ? " AND " : "")
                        + partyPredicate.Replace("@q", $"@q{i}");
                sql += ") OR (";
                for (var i = 0; i < canonicalTokens.Count; i++)
                    sql += (i > 0 ? " AND " : "")
                        + partyPredicate.Replace("@q", $"@a{i}");
                sql += "))";
            }
        }
        sql += $" ORDER BY kind, code LIMIT {ListLimit}";
        await using var command = CreateCommand(connection, null, sql);
        Add(command, "@company", companyId.Trim());
        if (!string.IsNullOrWhiteSpace(kind))
            Add(command, "@kind", kind.Trim().ToUpperInvariant());
        if (queryTokens.Count > 0)
        {
            for (var i = 0; i < queryTokens.Count; i++)
                Add(command, $"@q{i}", "%" + EscapeLike(queryTokens[i]) + "%");
            var canonicalTokens = SrchTok.CanonicalTokens(query);
            if (!canonicalTokens.SequenceEqual(queryTokens))
                for (var i = 0; i < canonicalTokens.Count; i++)
                    Add(command, $"@a{i}", "%" + EscapeLike(canonicalTokens[i]) + "%");
            var digits = new string(query.Where(char.IsDigit).ToArray());
            if (digits.Length >= 3 && queryTokens.Count == 1)
                Add(command, "@digits", "%" + EscapeLike(digits) + "%");
        }
        var result = new List<Party>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(MapParty(reader));
        return result;
    }

    /// <summary>Previews the next party code without consuming it. The
    /// actual code is allocated inside SavePartyAsync's write transaction.</summary>
    public async Task<string> NextPartyCodeAsync(string companyId, string kind, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var preview = await ResolvePartyCodeAsync(connection, transaction, companyId, kind,
                allocate: false, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return preview;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<string> ResolvePartyCodeAsync(
        DbConnection connection, DbTransaction transaction, string companyId, string kind,
        bool allocate, CancellationToken cancellationToken)
    {
        var normalizedKind = kind.Trim().ToUpperInvariant();
        var series = normalizedKind == "S" ? "SUP" : "CUS";
        var isPg = _provider == "PostgreSQL";
        var config = await SequenceAllocator.ReadConfigAsync(connection, transaction, isPg,
            companyId.Trim(), series, SequenceAllocator.DefaultConfig(series, yearlyByDefault: false),
            cancellationToken).ConfigureAwait(false);
        var prefixes = normalizedKind == "S"
            ? new[] { config.Prefix, "SUP" }
            : new[] { config.Prefix, "CUS", "CUST" };
        long seed = 0;
        foreach (var prefix in prefixes.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var documentPrefix = prefix + "-";
            var suffixStart = documentPrefix.Length + 1;
            var substr = isPg ? "SUBSTRING(code FROM @start)" : "SUBSTR(code, @start)";
            var predicate = isPg
                ? $"{substr} ~ '^[0-9]+$'"
                : $"{substr} GLOB '[0-9]*' AND {substr} NOT GLOB '*[^0-9]*'";
            await using var maxCommand = CreateCommand(connection, transaction, $"""
                SELECT COALESCE(MAX(CAST({substr} AS {(isPg ? "BIGINT" : "INTEGER")})), 0)
                FROM parties
                WHERE company_id = @company AND kind = @kind AND code LIKE @pattern AND {predicate}
                """);
            Add(maxCommand, "@company", companyId.Trim());
            Add(maxCommand, "@kind", normalizedKind);
            Add(maxCommand, "@pattern", $"{documentPrefix}%");
            Add(maxCommand, "@start", suffixStart);
            var value = Convert.ToInt64(
                await maxCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                CultureInfo.InvariantCulture);
            seed = Math.Max(seed, value);
        }

        if (allocate)
        {
            var value = await SequenceAllocator.AllocateAsync(connection, transaction, isPg,
                companyId.Trim(), series, 0, seed, config.StartValue - 1, cancellationToken)
                .ConfigureAwait(false);
            return SequenceAllocator.Format(config, 0, value);
        }

        var current = SequenceAllocator.PeekMax(connection, transaction, companyId.Trim(), series);
        var next = checked(Math.Max(Math.Max(seed, current), config.StartValue - 1) + 1);
        if (next > SequenceAllocator.MaxValue)
            throw new AppError(ErrorCodes.NumberingLimitReached, $"The '{series}' party sequence has reached its supported limit.");
        return SequenceAllocator.Format(config, 0, next);
    }

    public async Task SavePartyAsync(string companyId, Party party, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(party);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SavePartyCoreAsync(connection, transaction, companyId, party, userId, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false); throw; }
    }

    private async Task SavePartyCoreAsync(DbConnection connection, DbTransaction transaction, string companyId, Party party, string userId, CancellationToken cancellationToken)
    {
        // GL account and default currency must resolve against their
        // masters when set — free text would post nowhere.
        if (!string.IsNullOrWhiteSpace(party.GlAccountCode))
        {
            var companyGuid = await ResolveCompanyGuidAsync(connection, transaction, companyId, cancellationToken).ConfigureAwait(false);
            var postable = _provider == "PostgreSQL" ? "is_postable = TRUE" : "is_postable = 1";
            await using var glCheck = CreateCommand(connection, transaction,
                $"SELECT COUNT(*) FROM chart_of_accounts WHERE CAST(company_id AS TEXT) = @companyGuid AND account_code = @code AND {postable} AND {NotDeleted}");
            Add(glCheck, "@companyGuid", FormatGuid(companyGuid));
            Add(glCheck, "@code", party.GlAccountCode.Trim());
            if (Convert.ToInt64(await glCheck.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) == 0)
                throw new InvalidOperationException($"GL account '{party.GlAccountCode.Trim()}' was not found as a postable chart account.");
        }
        if (!string.IsNullOrWhiteSpace(party.DefaultCurrency))
        {
            await using var curCheck = CreateCommand(connection, transaction,
                $"SELECT COUNT(*) FROM currencies WHERE company_id = @company AND code = @code AND {NotDeleted}");
            Add(curCheck, "@company", companyId.Trim());
            Add(curCheck, "@code", party.DefaultCurrency.Trim().ToUpperInvariant());
            if (Convert.ToInt64(await curCheck.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) == 0)
                throw new InvalidOperationException($"Currency '{party.DefaultCurrency.Trim()}' is not defined in the currencies master.");
        }
            var exists = await ExistsByIdAsync(connection, transaction, "parties", companyId, party.Id, cancellationToken).ConfigureAwait(false);
            if (!exists)
            {
                var preview = await ResolvePartyCodeAsync(connection, transaction, companyId, party.Kind,
                    allocate: false, cancellationToken).ConfigureAwait(false);
                if (string.Equals(party.Code, preview, StringComparison.OrdinalIgnoreCase))
                    party.Code = await ResolvePartyCodeAsync(connection, transaction, companyId, party.Kind,
                        allocate: true, cancellationToken).ConfigureAwait(false);
            }
            await EnsureCodeUniqueAsync(connection, transaction, "parties", companyId, party.Code, party.Kind, party.Id, "Party", cancellationToken).ConfigureAwait(false);
            if (party.PartyGroupId.HasValue)
            {
                await using var groupCheck = CreateCommand(connection, transaction,
                    $"SELECT kind FROM party_groups WHERE company_id = @company AND id = @id AND {NotDeleted}");
                Add(groupCheck, "@company", companyId.Trim());
                Add(groupCheck, "@id", FormatGuid(party.PartyGroupId.Value));
                var groupKind = await groupCheck.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                if (groupKind is null or DBNull)
                    throw new InvalidOperationException("The party group was not found for this company.");
                if (!string.Equals(Convert.ToString(groupKind, CultureInfo.InvariantCulture), party.Kind, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The party group belongs to a different party kind.");
            }

            if (!exists)
            {
                // Step 4: every canonical party owns ONE stable ledger_id,
                // assigned here inside the save transaction above every
                // identity already in use (existing parties AND orphan
                // party_ledger rows), so a new party can never inherit a
                // stranger's balance.
                party.LedgerId = await NextLedgerIdAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
                await using var insert = CreateCommand(connection, transaction,
                    "INSERT INTO parties (id, company_id, kind, code, name_en, name_ar, party_group_id, tax_no, commercial_reg_no, credit_limit, credit_days, price_tier, gl_account_code, phone, mobile, email, address, is_active, notes, created_by, ledger_id, default_currency, risk_class, is_blacklisted, blacklist_reason, blacklisted_at, blacklisted_by) VALUES (@id, @company, @kind, @code, @nameEn, @nameAr, @group, @taxNo, @regNo, @creditLimit, @creditDays, @priceTier, @gl, @phone, @mobile, @email, @address, @isActive, @notes, @user, @ledgerId, @defaultCurrency, @riskClass, @isBlacklisted, @blacklistReason, @blacklistedAt, @blacklistedBy)");
                BindParty(insert, companyId, party, userId);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await using var update = CreateCommand(connection, transaction,
                    $"UPDATE parties SET kind = @kind, code = @code, name_en = @nameEn, name_ar = @nameAr, party_group_id = @group, tax_no = @taxNo, commercial_reg_no = @regNo, credit_limit = @creditLimit, credit_days = @creditDays, price_tier = @priceTier, gl_account_code = @gl, phone = @phone, mobile = @mobile, email = @email, address = @address, is_active = @isActive, notes = @notes, default_currency = @defaultCurrency, risk_class = @riskClass, is_blacklisted = @isBlacklisted, blacklist_reason = @blacklistReason, blacklisted_at = @blacklistedAt, blacklisted_by = @blacklistedBy, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND {NotDeleted}");
                BindParty(update, companyId, party, userId);
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Party could not be updated (missing or deleted).");
            }
    }

    /// <summary>Party + contacts + addresses + branches in ONE
    /// transaction: a child failure rolls the party save back too,
    /// and rows removed from the grids are soft-deleted by diff.</summary>
    public async Task SavePartyWithChildrenAsync(string companyId, Party party,
        IReadOnlyList<PartyContact> contacts, IReadOnlyList<PartyAddress> addresses, IReadOnlyList<PartyBranch> branches,
        string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(party);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SavePartyCoreAsync(connection, transaction, companyId, party, userId, cancellationToken).ConfigureAwait(false);
            await DiffDeleteChildrenAsync(connection, transaction, companyId, "party_contacts", party.Id, contacts.Select(c => c.Id), userId, cancellationToken).ConfigureAwait(false);
            foreach (var contact in contacts)
            {
                contact.PartyId = party.Id;
                await SavePartyContactCoreAsync(connection, transaction, companyId, contact, userId, cancellationToken).ConfigureAwait(false);
            }
            await DiffDeleteChildrenAsync(connection, transaction, companyId, "party_addresses", party.Id, addresses.Select(a => a.Id), userId, cancellationToken).ConfigureAwait(false);
            foreach (var address in addresses)
            {
                address.PartyId = party.Id;
                await SavePartyAddressCoreAsync(connection, transaction, companyId, address, userId, cancellationToken).ConfigureAwait(false);
            }
            await DiffDeleteChildrenAsync(connection, transaction, companyId, "party_branches", party.Id, branches.Select(b => b.Id), userId, cancellationToken).ConfigureAwait(false);
            foreach (var branch in branches)
            {
                branch.PartyId = party.Id;
                await SavePartyBranchCoreAsync(connection, transaction, companyId, branch, userId, cancellationToken).ConfigureAwait(false);
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private async Task DiffDeleteChildrenAsync(DbConnection connection, DbTransaction transaction, string companyId, string table, Guid partyId, IEnumerable<Guid> keepIds, string userId, CancellationToken cancellationToken)
    {
        var keep = keepIds.ToHashSet();
        await using var select = CreateCommand(connection, transaction,
            $"SELECT id FROM {table} WHERE company_id = @company AND party_id = @party AND {NotDeleted}");
        Add(select, "@company", companyId.Trim());
        Add(select, "@party", FormatGuid(partyId));
        var stored = new List<Guid>();
        await using (var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                if (Guid.TryParse(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture), out var id))
                    stored.Add(id);
        }
        foreach (var id in stored.Where(id => !keep.Contains(id)))
        {
            await using var delete = CreateCommand(connection, transaction,
                $"UPDATE {table} SET is_deleted = {DeletedValue}, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND {NotDeleted}");
            Add(delete, "@company", companyId.Trim());
            Add(delete, "@id", FormatGuid(id));
            Add(delete, "@user", userId);
            await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public Task SoftDeletePartyAsync(string companyId, Guid id, string userId, CancellationToken cancellationToken = default)
        => SoftDeleteAsync("parties", "Party", companyId, id, userId, cancellationToken);

    public async Task<int> CountPartyLedgerRefsAsync(string companyId, string kind, string code, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var ledgerId = await ResolveOwnLedgerIdAsync(connection, null, companyId, kind, code, cancellationToken).ConfigureAwait(false);
        if (ledgerId is null)
            return 0;
        await using var command = CreateCommand(connection, null,
            "SELECT COUNT(*) FROM party_ledger WHERE company_id = @company AND party_kind = @kind AND party_id = @party");
        Add(command, "@company", companyId.Trim());
        Add(command, "@kind", kind.Trim().ToUpperInvariant());
        Add(command, "@party", ledgerId.Value);
        return (int)Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    public async Task<LedgerBalance> GetPartyBalanceAsync(string companyId, string kind, string code, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        var balance = new LedgerBalance();
        if (string.IsNullOrWhiteSpace(kind) || string.IsNullOrWhiteSpace(code))
            return balance;
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var ledgerId = await ResolveOwnLedgerIdAsync(connection, null, companyId, kind, code, cancellationToken).ConfigureAwait(false);
        if (ledgerId is null)
            return balance;
        await using var command = CreateCommand(connection, null,
            "SELECT COALESCE(SUM(debit), 0), COALESCE(SUM(credit), 0) FROM party_ledger WHERE company_id = @company AND party_kind = @kind AND party_id = @party");
        Add(command, "@company", companyId.Trim());
        Add(command, "@kind", kind.Trim().ToUpperInvariant());
        Add(command, "@party", ledgerId.Value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            balance.Debit = ReadDecimal(reader, 0);
            balance.Credit = ReadDecimal(reader, 1);
        }
        return balance;
    }

    // ------------------------------------------- Party structure (W1, mig 095)

    public async Task<IReadOnlyList<PartyContact>> GetPartyContactsAsync(string companyId, Guid partyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT id, party_id, name, role, phone, mobile, email, is_primary, is_active, notes FROM party_contacts WHERE company_id = @company AND party_id = @party AND {NotDeleted} ORDER BY is_primary DESC, name");
        Add(command, "@company", companyId.Trim());
        Add(command, "@party", FormatGuid(partyId));
        var result = new List<PartyContact>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(new PartyContact
            {
                Id = ReadGuid(reader, 0), PartyId = ReadGuid(reader, 1),
                Name = ReadString(reader, 2) ?? string.Empty, Role = ReadString(reader, 3),
                Phone = ReadString(reader, 4), Mobile = ReadString(reader, 5), Email = ReadString(reader, 6),
                IsPrimary = ReadBool(reader, 7), IsActive = ReadBool(reader, 8), Notes = ReadString(reader, 9)
            });
        return result;
    }

    public async Task SavePartyContactAsync(string companyId, PartyContact contact, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(contact);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SavePartyContactCoreAsync(connection, transaction, companyId, contact, userId, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false); throw; }
    }

    private async Task SavePartyContactCoreAsync(DbConnection connection, DbTransaction transaction, string companyId, PartyContact contact, string userId, CancellationToken cancellationToken)
    {
            if (!await ExistsByIdAsync(connection, transaction, "parties", companyId, contact.PartyId, cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException("The party was not found for this company.");
            var exists = await ExistsByIdAsync(connection, transaction, "party_contacts", companyId, contact.Id, cancellationToken).ConfigureAwait(false);
            if (!exists)
            {
                await using var insert = CreateCommand(connection, transaction,
                    "INSERT INTO party_contacts (id, company_id, party_id, name, role, phone, mobile, email, is_primary, is_active, notes, created_by) VALUES (@id, @company, @party, @name, @role, @phone, @mobile, @email, @primary, @active, @notes, @user)");
                BindContact(insert, companyId, contact, userId);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await using var update = CreateCommand(connection, transaction,
                    $"UPDATE party_contacts SET name = @name, role = @role, phone = @phone, mobile = @mobile, email = @email, is_primary = @primary, is_active = @active, notes = @notes, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND {NotDeleted}");
                BindContact(update, companyId, contact, userId);
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Party contact could not be updated (missing or deleted).");
            }
            if (contact.IsPrimary)
                await ClearOtherPrimariesAsync(connection, transaction, companyId, "party_contacts", "is_primary", contact.PartyId, contact.Id, cancellationToken).ConfigureAwait(false);
            await SyncPartySummaryAsync(connection, transaction, companyId, contact.PartyId, cancellationToken).ConfigureAwait(false);
    }

    public async Task SoftDeletePartyContactAsync(string companyId, Guid id, string userId, CancellationToken cancellationToken = default)
    {
        await SoftDeleteChildAsync("party_contacts", companyId, id, userId, cancellationToken).ConfigureAwait(false);
        await ResyncPartySummaryAsync(companyId, id, "party_contacts", cancellationToken).ConfigureAwait(false);
    }

    private void BindContact(DbCommand command, string companyId, PartyContact contact, string userId)
    {
        Add(command, "@id", FormatGuid(contact.Id));
        Add(command, "@company", companyId.Trim());
        Add(command, "@party", FormatGuid(contact.PartyId));
        Add(command, "@name", contact.Name.Trim());
        Add(command, "@role", (object?)NullIfBlank(contact.Role) ?? DBNull.Value);
        Add(command, "@phone", (object?)NullIfBlank(contact.Phone) ?? DBNull.Value);
        Add(command, "@mobile", (object?)NullIfBlank(contact.Mobile) ?? DBNull.Value);
        Add(command, "@email", (object?)NullIfBlank(contact.Email) ?? DBNull.Value);
        Add(command, "@primary", DbBool(contact.IsPrimary));
        Add(command, "@active", DbBool(contact.IsActive));
        Add(command, "@notes", (object?)NullIfBlank(contact.Notes) ?? DBNull.Value);
        Add(command, "@user", userId);
    }

    public async Task<IReadOnlyList<PartyAddress>> GetPartyAddressesAsync(string companyId, Guid partyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT id, party_id, kind, city, country, postal_code, address, is_default, is_active, notes, building_no, district FROM party_addresses WHERE company_id = @company AND party_id = @party AND {NotDeleted} ORDER BY is_default DESC, kind");
        Add(command, "@company", companyId.Trim());
        Add(command, "@party", FormatGuid(partyId));
        var result = new List<PartyAddress>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(new PartyAddress
            {
                Id = ReadGuid(reader, 0), PartyId = ReadGuid(reader, 1),
                Kind = ReadString(reader, 2) ?? PartyAddressKinds.Delivery,
                City = ReadString(reader, 3), Country = ReadString(reader, 4), PostalCode = ReadString(reader, 5),
                Address = ReadString(reader, 6), IsDefault = ReadBool(reader, 7), IsActive = ReadBool(reader, 8),
                Notes = ReadString(reader, 9), BuildingNo = ReadString(reader, 10), District = ReadString(reader, 11)
            });
        return result;
    }

    public async Task SavePartyAddressAsync(string companyId, PartyAddress address, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(address);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SavePartyAddressCoreAsync(connection, transaction, companyId, address, userId, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false); throw; }
    }

    private async Task SavePartyAddressCoreAsync(DbConnection connection, DbTransaction transaction, string companyId, PartyAddress address, string userId, CancellationToken cancellationToken)
    {
            if (!await ExistsByIdAsync(connection, transaction, "parties", companyId, address.PartyId, cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException("The party was not found for this company.");
            var exists = await ExistsByIdAsync(connection, transaction, "party_addresses", companyId, address.Id, cancellationToken).ConfigureAwait(false);
            if (!exists)
            {
                await using var insert = CreateCommand(connection, transaction,
                    "INSERT INTO party_addresses (id, company_id, party_id, kind, city, country, postal_code, address, is_default, is_active, notes, created_by, building_no, district) VALUES (@id, @company, @party, @kind, @city, @country, @postal, @address, @isDefault, @active, @notes, @user, @building, @district)");
                BindAddress(insert, companyId, address, userId);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await using var update = CreateCommand(connection, transaction,
                    $"UPDATE party_addresses SET kind = @kind, city = @city, country = @country, postal_code = @postal, address = @address, is_default = @isDefault, is_active = @active, notes = @notes, building_no = @building, district = @district, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND {NotDeleted}");
                BindAddress(update, companyId, address, userId);
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Party address could not be updated (missing or deleted).");
            }
            if (address.IsDefault)
                await ClearOtherPrimariesAsync(connection, transaction, companyId, "party_addresses", "is_default", address.PartyId, address.Id, cancellationToken).ConfigureAwait(false);
            await SyncPartySummaryAsync(connection, transaction, companyId, address.PartyId, cancellationToken).ConfigureAwait(false);
    }

    public async Task SoftDeletePartyAddressAsync(string companyId, Guid id, string userId, CancellationToken cancellationToken = default)
    {
        await SoftDeleteChildAsync("party_addresses", companyId, id, userId, cancellationToken).ConfigureAwait(false);
        await ResyncPartySummaryAsync(companyId, id, "party_addresses", cancellationToken).ConfigureAwait(false);
    }

    private void BindAddress(DbCommand command, string companyId, PartyAddress address, string userId)
    {
        Add(command, "@id", FormatGuid(address.Id));
        Add(command, "@company", companyId.Trim());
        Add(command, "@party", FormatGuid(address.PartyId));
        Add(command, "@kind", address.Kind.Trim());
        Add(command, "@city", (object?)NullIfBlank(address.City) ?? DBNull.Value);
        Add(command, "@country", (object?)NullIfBlank(address.Country) ?? DBNull.Value);
        Add(command, "@postal", (object?)NullIfBlank(address.PostalCode) ?? DBNull.Value);
        Add(command, "@address", (object?)NullIfBlank(address.Address) ?? DBNull.Value);
        Add(command, "@isDefault", DbBool(address.IsDefault));
        Add(command, "@active", DbBool(address.IsActive));
        Add(command, "@notes", (object?)NullIfBlank(address.Notes) ?? DBNull.Value);
        Add(command, "@building", (object?)NullIfBlank(address.BuildingNo) ?? DBNull.Value);
        Add(command, "@district", (object?)NullIfBlank(address.District) ?? DBNull.Value);
        Add(command, "@user", userId);
    }

    public async Task<IReadOnlyList<PartyBranch>> GetPartyBranchesAsync(string companyId, Guid partyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT id, party_id, name, address, phone, is_active, notes FROM party_branches WHERE company_id = @company AND party_id = @party AND {NotDeleted} ORDER BY name");
        Add(command, "@company", companyId.Trim());
        Add(command, "@party", FormatGuid(partyId));
        var result = new List<PartyBranch>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(new PartyBranch
            {
                Id = ReadGuid(reader, 0), PartyId = ReadGuid(reader, 1),
                Name = ReadString(reader, 2) ?? string.Empty, Address = ReadString(reader, 3),
                Phone = ReadString(reader, 4), IsActive = ReadBool(reader, 5), Notes = ReadString(reader, 6)
            });
        return result;
    }

    public async Task SavePartyBranchAsync(string companyId, PartyBranch branch, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(branch);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SavePartyBranchCoreAsync(connection, transaction, companyId, branch, userId, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false); throw; }
    }

    private async Task SavePartyBranchCoreAsync(DbConnection connection, DbTransaction transaction, string companyId, PartyBranch branch, string userId, CancellationToken cancellationToken)
    {
            if (!await ExistsByIdAsync(connection, transaction, "parties", companyId, branch.PartyId, cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException("The party was not found for this company.");
            var exists = await ExistsByIdAsync(connection, transaction, "party_branches", companyId, branch.Id, cancellationToken).ConfigureAwait(false);
            if (!exists)
            {
                await using var insert = CreateCommand(connection, transaction,
                    "INSERT INTO party_branches (id, company_id, party_id, name, address, phone, is_active, notes, created_by) VALUES (@id, @company, @party, @name, @address, @phone, @active, @notes, @user)");
                BindBranch(insert, companyId, branch, userId);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await using var update = CreateCommand(connection, transaction,
                    $"UPDATE party_branches SET name = @name, address = @address, phone = @phone, is_active = @active, notes = @notes, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND {NotDeleted}");
                BindBranch(update, companyId, branch, userId);
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Party branch could not be updated (missing or deleted).");
            }
    }

    public Task SoftDeletePartyBranchAsync(string companyId, Guid id, string userId, CancellationToken cancellationToken = default)
        => SoftDeleteChildAsync("party_branches", companyId, id, userId, cancellationToken);

    private void BindBranch(DbCommand command, string companyId, PartyBranch branch, string userId)
    {
        Add(command, "@id", FormatGuid(branch.Id));
        Add(command, "@company", companyId.Trim());
        Add(command, "@party", FormatGuid(branch.PartyId));
        Add(command, "@name", branch.Name.Trim());
        Add(command, "@address", (object?)NullIfBlank(branch.Address) ?? DBNull.Value);
        Add(command, "@phone", (object?)NullIfBlank(branch.Phone) ?? DBNull.Value);
        Add(command, "@active", DbBool(branch.IsActive));
        Add(command, "@notes", (object?)NullIfBlank(branch.Notes) ?? DBNull.Value);
        Add(command, "@user", userId);
    }

    private async Task SoftDeleteChildAsync(string table, string companyId, Guid id, string userId, CancellationToken cancellationToken)
    {
        RequireCompany(companyId);
        if (id == Guid.Empty)
            throw new ArgumentException("Record is required.", nameof(id));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"UPDATE {table} SET is_deleted = {DeletedValue}, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND {NotDeleted}");
        Add(command, "@company", companyId.Trim());
        Add(command, "@id", FormatGuid(id));
        Add(command, "@user", userId);
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            throw new InvalidOperationException("Record was not found or is already deleted.");
    }

    private async Task ClearOtherPrimariesAsync(DbConnection connection, DbTransaction transaction, string companyId, string table, string flagColumn, Guid partyId, Guid keepId, CancellationToken cancellationToken)
    {
        var falseValue = _provider == "PostgreSQL" ? "false" : "0";
        await using var command = CreateCommand(connection, transaction,
            $"UPDATE {table} SET {flagColumn} = {falseValue} WHERE company_id = @company AND party_id = @party AND id <> @id AND {NotDeleted}");
        Add(command, "@company", companyId.Trim());
        Add(command, "@party", FormatGuid(partyId));
        Add(command, "@id", FormatGuid(keepId));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Keeps the party row's legacy single fields as the PRIMARY
    /// contact / DEFAULT address summary (W1 sync rule): the primary
    /// contact mirrors phone/mobile/email, the default address mirrors
    /// the address text. When no primary/default row exists the summary
    /// is left untouched (the card fields remain the summary of record).</summary>
    private async Task SyncPartySummaryAsync(DbConnection connection, DbTransaction transaction, string companyId, Guid partyId, CancellationToken cancellationToken)
    {
        string? phone = null, mobile = null, email = null;
        var hasContact = false;
        await using (var find = CreateCommand(connection, transaction,
            $"SELECT phone, mobile, email FROM party_contacts WHERE company_id = @company AND party_id = @party AND {NotDeleted} AND is_primary = {( _provider == "PostgreSQL" ? "true" : "1")} LIMIT 1"))
        {
            Add(find, "@company", companyId.Trim());
            Add(find, "@party", FormatGuid(partyId));
            await using var reader = await find.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                hasContact = true;
                phone = ReadString(reader, 0); mobile = ReadString(reader, 1); email = ReadString(reader, 2);
            }
        }
        if (hasContact)
        {
            await using var update = CreateCommand(connection, transaction,
                $"UPDATE parties SET phone = @phone, mobile = @mobile, email = @email, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND {NotDeleted}");
            Add(update, "@company", companyId.Trim());
            Add(update, "@id", FormatGuid(partyId));
            Add(update, "@phone", (object?)phone ?? DBNull.Value);
            Add(update, "@mobile", (object?)mobile ?? DBNull.Value);
            Add(update, "@email", (object?)email ?? DBNull.Value);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        string? address = null;
        var hasAddress = false;
        await using (var find = CreateCommand(connection, transaction,
            $"SELECT address FROM party_addresses WHERE company_id = @company AND party_id = @party AND {NotDeleted} AND is_default = {(_provider == "PostgreSQL" ? "true" : "1")} LIMIT 1"))
        {
            Add(find, "@company", companyId.Trim());
            Add(find, "@party", FormatGuid(partyId));
            await using var reader = await find.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                hasAddress = true;
                address = ReadString(reader, 0);
            }
        }
        if (hasAddress)
        {
            await using var update = CreateCommand(connection, transaction,
                $"UPDATE parties SET address = @address, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND {NotDeleted}");
            Add(update, "@company", companyId.Trim());
            Add(update, "@id", FormatGuid(partyId));
            Add(update, "@address", (object?)address ?? DBNull.Value);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ResyncPartySummaryAsync(string companyId, Guid childId, string childTable, CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        Guid partyId;
        await using (var find = CreateCommand(connection, null,
            $"SELECT party_id FROM {childTable} WHERE company_id = @company AND id = @id"))
        {
            Add(find, "@company", companyId.Trim());
            Add(find, "@id", FormatGuid(childId));
            var value = await find.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            if (value is null or DBNull)
                return;
            partyId = ReadGuidValue(value);
        }
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SyncPartySummaryAsync(connection, transaction, companyId, partyId, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false); throw; }
    }

    private static Guid ReadGuidValue(object value)
        => value is Guid g ? g : Guid.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!);

    /// <summary>
    /// Posts the party's opening balance in ONE transaction: a GL journal
    /// through GlPosting (Dr party control / Cr retained earnings 2104 for
    /// a customer debit opening; mirrored for credits and for suppliers),
    /// the matching party_ledger row (doc_kind 'OPN'), and the marker on
    /// the party row. The marker is the one-opening guard: while it is
    /// set, a second opening is refused (corrections go through a normal
    /// journal, never a silent re-opening).
    /// </summary>
    public async Task<string> PostPartyOpeningBalanceAsync(string companyId, string kind, string code, decimal signedAmount, DateOnly openingDate, string currencyCode, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (signedAmount == 0m)
            throw new InvalidOperationException("Opening balance amount cannot be zero.");
        var partyKind = kind.Trim().ToUpperInvariant();
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Party? party = null;
            await using (var find = CreateCommand(connection, transaction,
                $"SELECT {PartyColumns} FROM parties WHERE company_id = @company AND kind = @kind AND code = @code AND {NotDeleted}"))
            {
                Add(find, "@company", companyId.Trim());
                Add(find, "@kind", partyKind);
                Add(find, "@code", code.Trim());
                await using var reader = await find.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    party = MapParty(reader);
            }
            if (party is null)
                throw new InvalidOperationException($"Party '{code.Trim()}' was not found for this company.");
            if (party.OpeningBalanceAmount.HasValue || !string.IsNullOrWhiteSpace(party.OpeningJournalId))
                throw new InvalidOperationException($"Party '{code.Trim()}' already has an opening balance ({party.OpeningBalanceAmount}); a second opening is blocked. Post a correcting journal instead.");
            if (party.LedgerId <= 0)
                throw new InvalidOperationException("The party has no ledger identity; save the card first.");

            var companyGuid = await ResolveCompanyGuidAsync(connection, transaction, companyId, cancellationToken).ConfigureAwait(false);
            var controlAccount = !string.IsNullOrWhiteSpace(party.GlAccountCode)
                ? party.GlAccountCode!.Trim()
                : partyKind == PartyKinds.Customer ? GlAccounts.Receivable : GlAccounts.Payable;
            var openingEquity = GlPosting.ResolveOpeningBalanceEquity(
                connection, transaction, _provider, companyGuid);
            var amount = Math.Abs(signedAmount);
            // Orientation: a customer opening DEBIT (receivable) is
            // Dr control / Cr equity; a customer credit opening mirrors.
            // Suppliers mirror customers (a payable opening is a credit).
            var controlIsDebit = (partyKind == PartyKinds.Customer) == (signedAmount > 0);
            var lines = new[]
            {
                new GlLineRequest(controlAccount, controlIsDebit ? amount : 0m, controlIsDebit ? 0m : amount, null, $"Opening balance — {party.Code}"),
                new GlLineRequest(openingEquity, controlIsDebit ? 0m : amount, controlIsDebit ? amount : 0m, null, $"Opening balance — {party.Code}")
            };
            var sourceNo = $"OPN-{partyKind}-{party.Code}";
            var result = GlPosting.PostInTransaction(connection, transaction, _provider,
                new GlDocumentRequest(companyGuid, openingDate,
                    $"Opening balance — {partyKind} {party.Code} {party.NameEn}",
                    "OPN", party.Id.ToString("D"), sourceNo,
                    CoCur.Normalize(currencyCode), 0m, lines),
                userId);

            var companyCode = await PartyLedger.ResolveCompanyCodeAsync(connection, transaction, _provider, companyId, cancellationToken).ConfigureAwait(false);
            var ledgerDebit = partyKind == PartyKinds.Customer ? (signedAmount > 0 ? amount : 0m) : (signedAmount > 0 ? 0m : amount);
            var ledgerCredit = partyKind == PartyKinds.Customer ? (signedAmount > 0 ? 0m : amount) : (signedAmount > 0 ? amount : 0m);
            // Supplier signedAmount convention: positive = amount owed
            // (a credit balance), so the ledger row is a credit; the GL
            // above already mirrors through controlIsDebit.
            PartyLedger.WriteEntry(connection, transaction, _provider, companyCode, partyKind, party.LedgerId,
                "OPN", null, sourceNo, openingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ledgerDebit, ledgerCredit,
                CoCur.Normalize(currencyCode),
                "Opening balance", result.JournalEntryId.ToString("D"));

            await using (var mark = CreateCommand(connection, transaction,
                $"UPDATE parties SET opening_balance_amount = @amount, opening_balance_date = @date, opening_journal_id = @journal, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND {NotDeleted}"))
            {
                Add(mark, "@amount", signedAmount);
                Add(mark, "@date", openingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                Add(mark, "@journal", result.JournalEntryId.ToString("D"));
                Add(mark, "@user", userId);
                Add(mark, "@company", companyId.Trim());
                Add(mark, "@id", FormatGuid(party.Id));
                if (await mark.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("The opening-balance marker could not be stored.");
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result.JournalEntryId.ToString("D");
        }
        catch { await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false); throw; }
    }

    private async Task<Guid> ResolveCompanyGuidAsync(DbConnection connection, DbTransaction transaction, string companyId, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction,
            "SELECT company_id FROM companies WHERE company_code = @code");
        Add(command, "@code", companyId.Trim());
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (value is null or DBNull || !Guid.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out var guid))
            throw new InvalidOperationException($"Company '{companyId.Trim()}' has no Guid identity in the companies registry; the opening balance cannot post to GL.");
        return guid;
    }

    /// <summary>
    /// The party's OWN ledger id (migration 061): the single
    /// <c>parties.ledger_id</c> of the live party matched by
    /// (company, kind, code). This replaces the pre-unification resolution
    /// that parsed the code as a number and consulted a second party
    /// master — code "1" could inherit another party's balance (C-2).
    /// </summary>
    private async Task<long?> ResolveOwnLedgerIdAsync(DbConnection connection, DbTransaction? transaction, string companyId, string kind, string code, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(kind) || string.IsNullOrWhiteSpace(code))
            return null;
        return await PartyLedger.ResolveLedgerIdAsync(connection, transaction, _provider, companyId, kind, code, cancellationToken).ConfigureAwait(false);
    }

    private async Task<long> NextLedgerIdAsync(DbConnection connection, DbTransaction transaction, CancellationToken cancellationToken)
    {
        long maxParty = 0, maxLedger = 0;
        await using (var parties = CreateCommand(connection, transaction,
            "SELECT COALESCE(MAX(ledger_id), 0) FROM parties"))
        {
            maxParty = Convert.ToInt64(await parties.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
        }
        if (await TableExistsAsync(connection, transaction, "party_ledger", cancellationToken).ConfigureAwait(false))
        {
            await using var ledger = CreateCommand(connection, transaction,
                "SELECT COALESCE(MAX(party_id), 0) FROM party_ledger");
            maxLedger = Convert.ToInt64(await ledger.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
        }
        return Math.Max(maxParty, maxLedger) + 1;
    }

    private async Task<bool> TableExistsAsync(DbConnection connection, DbTransaction? transaction, string table, CancellationToken cancellationToken)
    {
        var sql = _provider == "PostgreSQL"
            ? "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = current_schema() AND table_name = @name"
            : "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = @name";
        await using var command = CreateCommand(connection, transaction, sql);
        Add(command, "@name", table);
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) > 0;
    }

    private void BindParty(DbCommand command, string companyId, Party party, string userId)
    {
        Add(command, "@id", FormatGuid(party.Id));
        Add(command, "@company", companyId.Trim());
        Add(command, "@kind", party.Kind.Trim().ToUpperInvariant());
        Add(command, "@code", party.Code.Trim());
        Add(command, "@nameEn", party.NameEn.Trim());
        Add(command, "@nameAr", (object?)NullIfBlank(party.NameAr) ?? DBNull.Value);
        Add(command, "@group", (object?)FormatNullableGuid(party.PartyGroupId) ?? DBNull.Value);
        Add(command, "@taxNo", (object?)NullIfBlank(party.TaxNo) ?? DBNull.Value);
        Add(command, "@regNo", (object?)NullIfBlank(party.CommercialRegNo) ?? DBNull.Value);
        Add(command, "@creditLimit", party.CreditLimit);
        Add(command, "@creditDays", party.CreditDays);
        Add(command, "@priceTier", (object?)NullIfBlank(party.PriceTier) ?? DBNull.Value);
        Add(command, "@gl", (object?)NullIfBlank(party.GlAccountCode) ?? DBNull.Value);
        Add(command, "@phone", (object?)NullIfBlank(party.Phone) ?? DBNull.Value);
        Add(command, "@mobile", (object?)NullIfBlank(party.Mobile) ?? DBNull.Value);
        Add(command, "@email", (object?)NullIfBlank(party.Email) ?? DBNull.Value);
        Add(command, "@address", (object?)NullIfBlank(party.Address) ?? DBNull.Value);
        Add(command, "@isActive", DbBool(party.IsActive));
        Add(command, "@notes", (object?)NullIfBlank(party.Notes) ?? DBNull.Value);
        Add(command, "@user", userId);
        Add(command, "@ledgerId", party.LedgerId);
        Add(command, "@defaultCurrency", (object?)NullIfBlank(party.DefaultCurrency) ?? DBNull.Value);
        Add(command, "@riskClass", (object?)NullIfBlank(party.RiskClass) ?? DBNull.Value);
        Add(command, "@isBlacklisted", DbBool(party.IsBlacklisted));
        Add(command, "@blacklistReason", (object?)NullIfBlank(party.BlacklistReason) ?? DBNull.Value);
        Add(command, "@blacklistedAt", (object?)NullIfBlank(party.BlacklistedAt) ?? DBNull.Value);
        Add(command, "@blacklistedBy", (object?)NullIfBlank(party.BlacklistedBy) ?? DBNull.Value);
    }

    private static Party MapParty(DbDataReader reader) => new()
    {
        Id = ReadGuid(reader, 0),
        Kind = ReadString(reader, 1) ?? PartyKinds.Customer,
        Code = ReadString(reader, 2) ?? string.Empty,
        NameEn = ReadString(reader, 3) ?? string.Empty,
        NameAr = ReadString(reader, 4),
        PartyGroupId = ReadNullableGuid(reader, 5),
        TaxNo = ReadString(reader, 6),
        CommercialRegNo = ReadString(reader, 7),
        CreditLimit = ReadDecimal(reader, 8),
        CreditDays = ReadInt(reader, 9),
        PriceTier = ReadString(reader, 10),
        GlAccountCode = ReadString(reader, 11),
        Phone = ReadString(reader, 12),
        Mobile = ReadString(reader, 13),
        Email = ReadString(reader, 14),
        Address = ReadString(reader, 15),
        IsActive = ReadBool(reader, 16),
        Notes = ReadString(reader, 17),
        LedgerId = reader.IsDBNull(18) ? 0 : Convert.ToInt64(reader.GetValue(18), CultureInfo.InvariantCulture),
        DefaultCurrency = ReadString(reader, 19),
        RiskClass = ReadString(reader, 20),
        IsBlacklisted = ReadBool(reader, 21),
        BlacklistReason = ReadString(reader, 22),
        BlacklistedAt = ReadString(reader, 23),
        BlacklistedBy = ReadString(reader, 24),
        OpeningBalanceAmount = reader.IsDBNull(25) ? null : ReadDecimal(reader, 25),
        OpeningBalanceDate = ReadString(reader, 26),
        OpeningJournalId = ReadString(reader, 27)
    };

    // ------------------------------------------------------------ Party groups

    public async Task<IReadOnlyList<PartyGroup>> GetPartyGroupsAsync(string companyId, string? kind = null, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var sql = $"SELECT id, kind, code, name_en, name_ar, parent_id, is_active FROM party_groups WHERE company_id = @company AND {NotDeleted}";
        if (!string.IsNullOrWhiteSpace(kind))
            sql += " AND kind = @kind";
        sql += $" ORDER BY kind, code LIMIT {ListLimit}";
        await using var command = CreateCommand(connection, null, sql);
        Add(command, "@company", companyId.Trim());
        if (!string.IsNullOrWhiteSpace(kind))
            Add(command, "@kind", kind.Trim().ToUpperInvariant());
        var result = new List<PartyGroup>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(MapPartyGroup(reader));
        return result;
    }

    public async Task<PartyGroup?> GetPartyGroupByCodeAsync(string companyId, string kind, string code, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(kind))
            return null;
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT id, kind, code, name_en, name_ar, parent_id, is_active FROM party_groups WHERE company_id = @company AND kind = @kind AND code = @code AND {NotDeleted}");
        Add(command, "@company", companyId.Trim());
        Add(command, "@kind", kind.Trim().ToUpperInvariant());
        Add(command, "@code", code.Trim());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? MapPartyGroup(reader) : null;
    }

    public async Task SavePartyGroupAsync(string companyId, PartyGroup group, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(group);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureCodeUniqueAsync(connection, transaction, "party_groups", companyId, group.Code, group.Kind, group.Id, "Party group", cancellationToken).ConfigureAwait(false);
            if (group.ParentId.HasValue)
            {
                if (group.ParentId.Value == group.Id)
                    throw new InvalidOperationException("A party group cannot be its own parent.");
                await using var parentCheck = CreateCommand(connection, transaction,
                    $"SELECT kind FROM party_groups WHERE company_id = @company AND id = @id AND {NotDeleted}");
                Add(parentCheck, "@company", companyId.Trim());
                Add(parentCheck, "@id", FormatGuid(group.ParentId.Value));
                var parentKind = await parentCheck.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                if (parentKind is null or DBNull)
                    throw new InvalidOperationException("The parent party group was not found for this company.");
                if (!string.Equals(Convert.ToString(parentKind, CultureInfo.InvariantCulture), group.Kind, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The parent party group belongs to a different party kind.");
            }

            var exists = await ExistsByIdAsync(connection, transaction, "party_groups", companyId, group.Id, cancellationToken).ConfigureAwait(false);
            if (!exists)
            {
                await using var insert = CreateCommand(connection, transaction,
                    "INSERT INTO party_groups (id, company_id, kind, code, name_en, name_ar, parent_id, is_active, created_by) VALUES (@id, @company, @kind, @code, @nameEn, @nameAr, @parent, @isActive, @user)");
                BindPartyGroup(insert, companyId, group, userId);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await using var update = CreateCommand(connection, transaction,
                    $"UPDATE party_groups SET kind = @kind, code = @code, name_en = @nameEn, name_ar = @nameAr, parent_id = @parent, is_active = @isActive, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND {NotDeleted}");
                BindPartyGroup(update, companyId, group, userId);
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Party group could not be updated (missing or deleted).");
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public Task SoftDeletePartyGroupAsync(string companyId, Guid id, string userId, CancellationToken cancellationToken = default)
        => SoftDeleteAsync("party_groups", "Party group", companyId, id, userId, cancellationToken);

    private void BindPartyGroup(DbCommand command, string companyId, PartyGroup group, string userId)
    {
        Add(command, "@id", FormatGuid(group.Id));
        Add(command, "@company", companyId.Trim());
        Add(command, "@kind", group.Kind.Trim().ToUpperInvariant());
        Add(command, "@code", group.Code.Trim());
        Add(command, "@nameEn", group.NameEn.Trim());
        Add(command, "@nameAr", (object?)NullIfBlank(group.NameAr) ?? DBNull.Value);
        Add(command, "@parent", (object?)FormatNullableGuid(group.ParentId) ?? DBNull.Value);
        Add(command, "@isActive", DbBool(group.IsActive));
        Add(command, "@user", userId);
    }

    private static PartyGroup MapPartyGroup(DbDataReader reader) => new()
    {
        Id = ReadGuid(reader, 0),
        Kind = ReadString(reader, 1) ?? PartyKinds.Customer,
        Code = ReadString(reader, 2) ?? string.Empty,
        NameEn = ReadString(reader, 3) ?? string.Empty,
        NameAr = ReadString(reader, 4),
        ParentId = ReadNullableGuid(reader, 5),
        IsActive = ReadBool(reader, 6)
    };

    // -------------------------------------------------------------- Sales reps

    public async Task<IReadOnlyList<SalesRep>> GetSalesRepsAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT id, code, name_en, name_ar, phone, commission_pct, target_amount, group_id, is_active, gl_account_code, address, email, mobile, commission_type, branch_code, barcode, currency_code, credit_limit, linked_user_id, supervisor_id, cost_center_code FROM sales_reps WHERE company_id = @company AND {NotDeleted} ORDER BY code LIMIT {ListLimit}");
        Add(command, "@company", companyId.Trim());
        var result = new List<SalesRep>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(MapSalesRep(reader));
        return result;
    }

    public async Task<SalesRep?> GetSalesRepByCodeAsync(string companyId, string code, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (string.IsNullOrWhiteSpace(code))
            return null;
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT id, code, name_en, name_ar, phone, commission_pct, target_amount, group_id, is_active, gl_account_code, address, email, mobile, commission_type, branch_code, barcode, currency_code, credit_limit, linked_user_id, supervisor_id, cost_center_code FROM sales_reps WHERE company_id = @company AND code = @code AND {NotDeleted}");
        Add(command, "@company", companyId.Trim());
        Add(command, "@code", code.Trim());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? MapSalesRep(reader) : null;
    }

    public async Task SaveSalesRepAsync(string companyId, SalesRep rep, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(rep);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureCodeUniqueAsync(connection, transaction, "sales_reps", companyId, rep.Code, null, rep.Id, "Sales rep", cancellationToken).ConfigureAwait(false);
            if (rep.GroupId.HasValue && !await ExistsByIdAsync(connection, transaction, "sales_rep_groups", companyId, rep.GroupId.Value, cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException("The sales rep group was not found for this company.");
            if (rep.CreditLimit < 0m)
                throw new InvalidOperationException("The sales rep credit limit cannot be negative.");
            if (!string.IsNullOrWhiteSpace(rep.CommissionType)
                && rep.CommissionType.Trim() is not ("Percent" or "Fixed" or "PerUnit"))
                throw new InvalidOperationException("The sales rep commission type must be Percent, Fixed or PerUnit.");
            if (rep.SupervisorId.HasValue)
            {
                if (rep.SupervisorId.Value == rep.Id)
                    throw new InvalidOperationException("A sales rep cannot be their own supervisor.");
                if (!await ExistsByIdAsync(connection, transaction, "sales_reps", companyId, rep.SupervisorId.Value, cancellationToken).ConfigureAwait(false))
                    throw new InvalidOperationException("The sales rep supervisor was not found for this company.");
            }

            var exists = await ExistsByIdAsync(connection, transaction, "sales_reps", companyId, rep.Id, cancellationToken).ConfigureAwait(false);
            if (!exists)
            {
                await using var insert = CreateCommand(connection, transaction,
                    "INSERT INTO sales_reps (id, company_id, code, name_en, name_ar, phone, commission_pct, target_amount, group_id, is_active, gl_account_code, address, email, mobile, commission_type, branch_code, barcode, currency_code, credit_limit, linked_user_id, supervisor_id, cost_center_code, created_by) VALUES (@id, @company, @code, @nameEn, @nameAr, @phone, @commission, @target, @group, @isActive, @glAccount, @address, @email, @mobile, @commissionType, @branch, @barcode, @currency, @creditLimit, @linkedUser, @supervisor, @costCenter, @user)");
                BindSalesRep(insert, companyId, rep, userId);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await using var update = CreateCommand(connection, transaction,
                    $"UPDATE sales_reps SET code = @code, name_en = @nameEn, name_ar = @nameAr, phone = @phone, commission_pct = @commission, target_amount = @target, group_id = @group, is_active = @isActive, gl_account_code = @glAccount, address = @address, email = @email, mobile = @mobile, commission_type = @commissionType, branch_code = @branch, barcode = @barcode, currency_code = @currency, credit_limit = @creditLimit, linked_user_id = @linkedUser, supervisor_id = @supervisor, cost_center_code = @costCenter, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND {NotDeleted}");
                BindSalesRep(update, companyId, rep, userId);
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Sales rep could not be updated (missing or deleted).");
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public Task SoftDeleteSalesRepAsync(string companyId, Guid id, string userId, CancellationToken cancellationToken = default)
        => SoftDeleteAsync("sales_reps", "Sales rep", companyId, id, userId, cancellationToken);

    private void BindSalesRep(DbCommand command, string companyId, SalesRep rep, string userId)
    {
        Add(command, "@id", FormatGuid(rep.Id));
        Add(command, "@company", companyId.Trim());
        Add(command, "@code", rep.Code.Trim());
        Add(command, "@nameEn", rep.NameEn.Trim());
        Add(command, "@nameAr", (object?)NullIfBlank(rep.NameAr) ?? DBNull.Value);
        Add(command, "@phone", (object?)NullIfBlank(rep.Phone) ?? DBNull.Value);
        Add(command, "@commission", rep.CommissionPct);
        Add(command, "@target", rep.TargetAmount);
        Add(command, "@group", (object?)FormatNullableGuid(rep.GroupId) ?? DBNull.Value);
        Add(command, "@isActive", DbBool(rep.IsActive));
        Add(command, "@glAccount", (object?)NullIfBlank(rep.GlAccountCode) ?? DBNull.Value);
        Add(command, "@address", (object?)NullIfBlank(rep.Address) ?? DBNull.Value);
        Add(command, "@email", (object?)NullIfBlank(rep.Email) ?? DBNull.Value);
        Add(command, "@mobile", (object?)NullIfBlank(rep.Mobile) ?? DBNull.Value);
        Add(command, "@commissionType", string.IsNullOrWhiteSpace(rep.CommissionType) ? "Percent" : rep.CommissionType.Trim());
        Add(command, "@branch", (object?)NullIfBlank(rep.BranchCode) ?? DBNull.Value);
        Add(command, "@barcode", (object?)NullIfBlank(rep.Barcode) ?? DBNull.Value);
        Add(command, "@currency", (object?)NullIfBlank(rep.CurrencyCode) ?? DBNull.Value);
        Add(command, "@creditLimit", rep.CreditLimit);
        Add(command, "@linkedUser", (object?)NullIfBlank(rep.LinkedUserId) ?? DBNull.Value);
        Add(command, "@supervisor", (object?)FormatNullableGuid(rep.SupervisorId) ?? DBNull.Value);
        Add(command, "@costCenter", (object?)NullIfBlank(rep.CostCenterCode) ?? DBNull.Value);
        Add(command, "@user", userId);
    }

    private static SalesRep MapSalesRep(DbDataReader reader) => new()
    {
        Id = ReadGuid(reader, 0),
        Code = ReadString(reader, 1) ?? string.Empty,
        NameEn = ReadString(reader, 2) ?? string.Empty,
        NameAr = ReadString(reader, 3),
        Phone = ReadString(reader, 4),
        CommissionPct = ReadDecimal(reader, 5),
        TargetAmount = ReadDecimal(reader, 6),
        GroupId = ReadNullableGuid(reader, 7),
        IsActive = ReadBool(reader, 8),
        GlAccountCode = ReadString(reader, 9),
        Address = ReadString(reader, 10),
        Email = ReadString(reader, 11),
        Mobile = ReadString(reader, 12),
        CommissionType = ReadString(reader, 13) ?? "Percent",
        BranchCode = ReadString(reader, 14),
        Barcode = ReadString(reader, 15),
        CurrencyCode = ReadString(reader, 16),
        CreditLimit = ReadDecimal(reader, 17),
        LinkedUserId = ReadString(reader, 18),
        SupervisorId = ReadNullableGuid(reader, 19),
        CostCenterCode = ReadString(reader, 20)
    };

    // -------------------------------------------------------- Sales rep groups

    public async Task<IReadOnlyList<SalesRepGroup>> GetSalesRepGroupsAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT id, code, name_en, name_ar, is_active FROM sales_rep_groups WHERE company_id = @company AND {NotDeleted} ORDER BY code LIMIT {ListLimit}");
        Add(command, "@company", companyId.Trim());
        var result = new List<SalesRepGroup>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(MapSalesRepGroup(reader));
        return result;
    }

    public async Task<SalesRepGroup?> GetSalesRepGroupByCodeAsync(string companyId, string code, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (string.IsNullOrWhiteSpace(code))
            return null;
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT id, code, name_en, name_ar, is_active FROM sales_rep_groups WHERE company_id = @company AND code = @code AND {NotDeleted}");
        Add(command, "@company", companyId.Trim());
        Add(command, "@code", code.Trim());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? MapSalesRepGroup(reader) : null;
    }

    public async Task SaveSalesRepGroupAsync(string companyId, SalesRepGroup group, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(group);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureCodeUniqueAsync(connection, transaction, "sales_rep_groups", companyId, group.Code, null, group.Id, "Sales rep group", cancellationToken).ConfigureAwait(false);
            var exists = await ExistsByIdAsync(connection, transaction, "sales_rep_groups", companyId, group.Id, cancellationToken).ConfigureAwait(false);
            if (!exists)
            {
                await using var insert = CreateCommand(connection, transaction,
                    "INSERT INTO sales_rep_groups (id, company_id, code, name_en, name_ar, is_active, created_by) VALUES (@id, @company, @code, @nameEn, @nameAr, @isActive, @user)");
                BindSalesRepGroup(insert, companyId, group, userId);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await using var update = CreateCommand(connection, transaction,
                    $"UPDATE sales_rep_groups SET code = @code, name_en = @nameEn, name_ar = @nameAr, is_active = @isActive, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND {NotDeleted}");
                BindSalesRepGroup(update, companyId, group, userId);
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Sales rep group could not be updated (missing or deleted).");
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public Task SoftDeleteSalesRepGroupAsync(string companyId, Guid id, string userId, CancellationToken cancellationToken = default)
        => SoftDeleteAsync("sales_rep_groups", "Sales rep group", companyId, id, userId, cancellationToken);

    private void BindSalesRepGroup(DbCommand command, string companyId, SalesRepGroup group, string userId)
    {
        Add(command, "@id", FormatGuid(group.Id));
        Add(command, "@company", companyId.Trim());
        Add(command, "@code", group.Code.Trim());
        Add(command, "@nameEn", group.NameEn.Trim());
        Add(command, "@nameAr", (object?)NullIfBlank(group.NameAr) ?? DBNull.Value);
        Add(command, "@isActive", DbBool(group.IsActive));
        Add(command, "@user", userId);
    }

    private static SalesRepGroup MapSalesRepGroup(DbDataReader reader) => new()
    {
        Id = ReadGuid(reader, 0),
        Code = ReadString(reader, 1) ?? string.Empty,
        NameEn = ReadString(reader, 2) ?? string.Empty,
        NameAr = ReadString(reader, 3),
        IsActive = ReadBool(reader, 4)
    };

    // ---------------------------------------------------------- Shared helpers
    // Table names below are internal constants only (never caller input), so
    // interpolating them is safe; every value is always a bound parameter.

    private async Task EnsureCodeUniqueAsync(DbConnection connection, DbTransaction transaction, string table, string companyId, string code, string? kind, Guid selfId, string entityName, CancellationToken cancellationToken)
    {
        var sql = $"SELECT COUNT(*) FROM {table} WHERE company_id = @company AND code = @code AND {NotDeleted} AND id <> @id";
        if (kind is not null)
            sql += " AND kind = @kind";
        await using var command = CreateCommand(connection, transaction, sql);
        Add(command, "@company", companyId.Trim());
        Add(command, "@code", code.Trim());
        Add(command, "@id", FormatGuid(selfId));
        if (kind is not null)
            Add(command, "@kind", kind.Trim().ToUpperInvariant());
        if (Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) > 0)
            throw new InvalidOperationException($"{entityName} code '{code.Trim()}' already exists for this company.");
    }

    private async Task<bool> ExistsByIdAsync(DbConnection connection, DbTransaction? transaction, string table, string companyId, Guid id, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction,
            $"SELECT COUNT(*) FROM {table} WHERE company_id = @company AND id = @id AND {NotDeleted}");
        Add(command, "@company", companyId.Trim());
        Add(command, "@id", FormatGuid(id));
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) == 1;
    }

    private async Task SoftDeleteAsync(string table, string entityName, string companyId, Guid id, string userId, CancellationToken cancellationToken)
    {
        RequireCompany(companyId);
        if (id == Guid.Empty)
            throw new ArgumentException($"{entityName} is required.", nameof(id));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Delete guards re-checked inside the delete transaction so a
            // reference created concurrently cannot slip past the service.
            if (table == "cost_centers")
            {
                string? code;
                await using (var find = CreateCommand(connection, transaction,
                    $"SELECT code FROM cost_centers WHERE company_id = @company AND id = @id AND {NotDeleted}"))
                {
                    Add(find, "@company", companyId.Trim());
                    Add(find, "@id", FormatGuid(id));
                    var value = await find.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                    code = value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
                }
                if (code is null)
                    throw new InvalidOperationException("Cost center was not found or is already deleted.");
                if (await CountCostCenterJournalRefsAsync(connection, transaction, companyId, code, cancellationToken).ConfigureAwait(false) > 0)
                    throw new InvalidOperationException($"Cost center '{code}' cannot be deleted because journal lines reference it. Deactivate it instead.");
                await using var children = CreateCommand(connection, transaction,
                    $"SELECT COUNT(*) FROM cost_centers WHERE company_id = @company AND parent_id = @id AND {NotDeleted}");
                Add(children, "@company", companyId.Trim());
                Add(children, "@id", FormatGuid(id));
                if (Convert.ToInt64(await children.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) > 0)
                    throw new InvalidOperationException("Cost center cannot be deleted while it has child cost centers.");
            }
            if (table == "parties")
            {
                string? kind;
                string? code;
                await using (var find = CreateCommand(connection, transaction,
                    $"SELECT kind, code FROM parties WHERE company_id = @company AND id = @id AND {NotDeleted}"))
                {
                    Add(find, "@company", companyId.Trim());
                    Add(find, "@id", FormatGuid(id));
                    await using var reader = await find.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                    if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        throw new InvalidOperationException("Party was not found or is already deleted.");
                    kind = ReadString(reader, 0);
                    code = ReadString(reader, 1);
                }
                var ownLedgerId = await ResolveOwnLedgerIdAsync(connection, transaction, companyId, kind!, code!, cancellationToken).ConfigureAwait(false);
                if (ownLedgerId is not null)
                {
                    await using var refs = CreateCommand(connection, transaction,
                        "SELECT COUNT(*) FROM party_ledger WHERE company_id = @company AND party_kind = @kind AND party_id = @party");
                    Add(refs, "@company", companyId.Trim());
                    Add(refs, "@kind", kind!.Trim().ToUpperInvariant());
                    Add(refs, "@party", ownLedgerId.Value);
                    if (Convert.ToInt64(await refs.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) > 0)
                        throw new InvalidOperationException($"Party '{code}' cannot be deleted because party ledger entries reference it. Deactivate it instead.");
                }
            }

            await using var command = CreateCommand(connection, transaction,
                $"UPDATE {table} SET is_deleted = {DeletedValue}, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND {NotDeleted}");
            Add(command, "@company", companyId.Trim());
            Add(command, "@id", FormatGuid(id));
            Add(command, "@user", userId);
            if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new InvalidOperationException($"{entityName} was not found or is already deleted.");
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private static void RequireCompany(string companyId)
    {
        if (string.IsNullOrWhiteSpace(companyId))
            throw new ArgumentException("Company is required.", nameof(companyId));
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string EscapeLike(string value)
        => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);

    private static string FormatDate(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private object DbBool(bool value) => _provider == "PostgreSQL" ? value : (value ? 1 : 0);

    private DbConnection CreateConnection() => _provider == "SQLite"
        ? new SqliteConnection(_connectionString)
        : new GuardedPgConnection(_connectionString);

    private static DbCommand CreateCommand(DbConnection connection, DbTransaction? transaction, string sql)
    {
        var command = connection.CreateCommand();
        if (transaction != null)
            command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private object FormatGuid(Guid value) => _provider == "PostgreSQL" ? value : value.ToString();

    private object? FormatNullableGuid(Guid? value) => value.HasValue ? FormatGuid(value.Value) : null;

    private static Guid ReadGuid(DbDataReader reader, int ordinal)
    {
        var value = reader.GetValue(ordinal);
        return value switch
        {
            Guid g => g,
            string s when Guid.TryParse(s, out var parsed) => parsed,
            _ => Guid.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!)
        };
    }

    private static Guid? ReadNullableGuid(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? null : ReadGuid(reader, ordinal);

    private static string? ReadString(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? null : Convert.ToString(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static bool ReadBool(DbDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
            return false;
        var value = reader.GetValue(ordinal);
        return value switch
        {
            bool b => b,
            long l => l != 0,
            int i => i != 0,
            short s => s != 0,
            _ => Convert.ToBoolean(value, CultureInfo.InvariantCulture)
        };
    }

    private static int ReadInt(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? 0 : Convert.ToInt32(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static decimal ReadDecimal(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? 0m : Convert.ToDecimal(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static decimal? ReadNullableDecimal(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? null : Convert.ToDecimal(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static DateOnly? ReadDate(DbDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
            return null;
        var value = reader.GetValue(ordinal);
        return value switch
        {
            DateOnly d => d,
            DateTime dt => DateOnly.FromDateTime(dt),
            string s when s.Length >= 10 && DateOnly.TryParse(s[..10], CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null
        };
    }

    private static string NormalizeProvider(string provider) => (provider ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "sqlite" or "sqlite3" => "SQLite",
        "postgres" or "postgresql" or "npgsql" => "PostgreSQL",
        _ => throw new NotSupportedException($"Unsupported database provider '{provider}'. Use SQLite or PostgreSQL.")
    };
}
