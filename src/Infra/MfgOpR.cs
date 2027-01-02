using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;
using ShouTech.Infra;

namespace ShouTech.Infrastructure;

/// <summary>
/// Provider-neutral manufacturing operations persistence (migration
/// 147): work centers, job cards and time tracking. Parameterized SQL
/// only, company scoping on every statement, single-transaction
/// writes — the MfgOrderRepository conventions.
///
/// Job cards are generated from the BOM routing when an order is
/// confirmed (MfgOrderRepository calls
/// <see cref="GenerateCardsInTransactionAsync"/> inside its Confirm
/// transaction). Recording time prices the entry at the work center's
/// hourly rate and posts Dr WIP / Cr Applied Manufacturing Overhead
/// (source type MFG-OPER) while accumulating the order's cost, so the
/// staged Finish values finished goods including real operation cost.
/// Order cancel reverses MFG-OPER entries with the other staged GL
/// and cancels open cards.
/// </summary>
public sealed class MfgOpsRepository : IMfgOpsRepository
{
    private readonly string _provider;
    private readonly string _connectionString;

    public MfgOpsRepository(string provider, string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("A database connection string is required.", nameof(connectionString));
        _provider = NormalizeProvider(provider);
        _connectionString = connectionString;
    }

    private string NotDeleted => _provider == "PostgreSQL" ? "is_deleted = false" : "is_deleted = 0";
    private string NowExpr => _provider == "PostgreSQL" ? "now()" : "datetime('now')";

    // ------------------------------------------------------------------
    // Work centers
    // ------------------------------------------------------------------
    public async Task<IReadOnlyList<WorkCenter>> GetWorkCentersAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT id, code, name, hourly_rate, notes FROM mfg_work_centers WHERE company_id = @company AND {NotDeleted} ORDER BY code");
        Add(command, "@company", companyId.Trim());
        var result = new List<WorkCenter>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(ReadWorkCenter(reader));
        return result;
    }

    public async Task SaveWorkCenterAsync(string companyId, WorkCenter workCenter, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(workCenter);
        if (string.IsNullOrWhiteSpace(workCenter.Code))
            throw new InvalidOperationException("The work center code is required.");
        if (string.IsNullOrWhiteSpace(workCenter.Name))
            throw new InvalidOperationException("The work center name is required.");
        if (workCenter.HourlyRate < 0)
            throw new InvalidOperationException("The work center hourly rate cannot be negative.");

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (workCenter.Id == Guid.Empty) workCenter.Id = Guid.NewGuid();
            await using (var dup = CreateCommand(connection, transaction,
                $"SELECT COUNT(*) FROM mfg_work_centers WHERE company_id = @company AND code = @code AND id <> @id AND {NotDeleted}"))
            {
                Add(dup, "@company", companyId.Trim());
                Add(dup, "@code", workCenter.Code.Trim());
                Add(dup, "@id", FormatGuid(workCenter.Id));
                if (Convert.ToInt64(await dup.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) > 0)
                    throw new InvalidOperationException($"Work center code '{workCenter.Code.Trim()}' already exists for this company.");
            }

            var exists = await ScalarExistsAsync(connection, transaction,
                $"SELECT COUNT(*) FROM mfg_work_centers WHERE company_id = @company AND id = @id AND {NotDeleted}",
                companyId, workCenter.Id, cancellationToken).ConfigureAwait(false);
            if (!exists)
            {
                await using var insert = CreateCommand(connection, transaction,
                    "INSERT INTO mfg_work_centers (id, company_id, code, name, hourly_rate, notes, created_by) VALUES (@id, @company, @code, @name, @rate, @notes, @user)");
                BindWorkCenter(insert, companyId, workCenter, userId);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await using var update = CreateCommand(connection, transaction,
                    $"UPDATE mfg_work_centers SET code = @code, name = @name, hourly_rate = @rate, notes = @notes, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND {NotDeleted}");
                BindWorkCenter(update, companyId, workCenter, userId);
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Work center could not be updated (missing or deleted).");
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task DeleteWorkCenterAsync(string companyId, Guid workCenterId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (workCenterId == Guid.Empty) throw new ArgumentException("Work center is required.", nameof(workCenterId));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // A work center that a live routing or an open job card
            // still uses cannot disappear under them.
            var inUse = await ScalarCountAsync(connection, transaction,
                "SELECT (SELECT COUNT(*) FROM mfg_bom_operations o JOIN mfg_boms b ON b.id = o.bom_id " +
                $"WHERE o.work_center_id = @id AND b.company_id = @company AND b.{NotDeleted}) + " +
                "(SELECT COUNT(*) FROM mfg_job_cards WHERE work_center_id = @id AND company_id = @company " +
                $"AND status IN ('Pending','InProgress') AND {NotDeleted})",
                companyId, workCenterId, cancellationToken).ConfigureAwait(false);
            if (inUse > 0)
                throw new InvalidOperationException("The work center is still used by a bill-of-items routing or an open job card.");

            await using var command = CreateCommand(connection, transaction,
                $"UPDATE mfg_work_centers SET is_deleted = {(_provider == "PostgreSQL" ? "true" : "1")}, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND {NotDeleted}");
            Add(command, "@user", userId);
            Add(command, "@company", companyId.Trim());
            Add(command, "@id", FormatGuid(workCenterId));
            if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("Work center was not found for this company.");
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    // ------------------------------------------------------------------
    // Job cards
    // ------------------------------------------------------------------
    public async Task<IReadOnlyList<JobCard>> GetJobCardsAsync(string companyId, Guid orderId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (orderId == Guid.Empty) throw new ArgumentException("Order is required.", nameof(orderId));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await ReadJobCardsAsync(connection, null, companyId, orderId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<MfgOrder>> GetJobCardOrdersAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT id, doc_no, item_code, item_name, qty, status, bom_id FROM mfg_orders WHERE company_id = @company AND status IN ('Confirmed','InProcess','Completed') AND {NotDeleted} ORDER BY doc_no DESC");
        Add(command, "@company", companyId.Trim());
        var result = new List<MfgOrder>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new MfgOrder
            {
                Id = ReadGuid(reader, 0),
                DocNo = Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture),
                ItemCode = ReadString(reader, 2) ?? string.Empty,
                ItemName = ReadString(reader, 3),
                Qty = ReadDecimal(reader, 4),
                Status = ReadString(reader, 5) ?? string.Empty,
                BomId = reader.IsDBNull(6) ? null : ReadGuid(reader, 6)
            });
        }
        return result;
    }

    public async Task<IReadOnlyList<JobCard>> GenerateJobCardsAsync(string companyId, Guid orderId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (orderId == Guid.Empty) throw new ArgumentException("Order is required.", nameof(orderId));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.MfgOrdersTable, orderId.ToString("D"));
            var order = await LoadOrderHeaderAsync(connection, transaction, companyId, orderId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Manufacturing order was not found for this company.");
            EnsurePeriodOpen(connection, transaction, companyId, order.DocDate);
            if (order.Status is not (MfgOrderStatuses.Confirmed or MfgOrderStatuses.InProcess))
                throw StageError(order, "generate job cards");
            await GenerateCardsInTransactionAsync(connection, transaction, _provider, companyId, order, userId, cancellationToken).ConfigureAwait(false);
            var cards = await ReadJobCardsAsync(connection, transaction, companyId, orderId, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return cards;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task StartJobCardAsync(string companyId, Guid jobCardId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (jobCardId == Guid.Empty) throw new ArgumentException("Job card is required.", nameof(jobCardId));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.MfgJobCardsTable, jobCardId.ToString("D"));
            var card = await LoadJobCardAsync(connection, transaction, companyId, jobCardId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Job card was not found for this company.");
            var order = await LoadOrderHeaderAsync(connection, transaction, companyId, card.OrderId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Manufacturing order was not found for this company.");
            EnsurePeriodOpen(connection, transaction, companyId, order.DocDate);
            if (order.Status is not (MfgOrderStatuses.Confirmed or MfgOrderStatuses.InProcess))
                throw StageError(order, "start a job card");
            if (card.Status != JobCardStatuses.Pending)
                throw StateError(card, "start");

            // Sequence discipline: an earlier unfinished step blocks
            // this start (MFG-1008).
            var blockers = await ScalarCountAsync(connection, transaction,
                $"SELECT COUNT(*) FROM mfg_job_cards WHERE order_id = @id AND step_no < @step AND status <> 'Completed' AND {NotDeleted}",
                card.OrderId, card.StepNo, cancellationToken).ConfigureAwait(false);
            if (blockers > 0)
                throw new AppError(ErrorCodes.JobCardSequenceViolation,
                    $"Job card step {card.StepNo} cannot start before the previous step is completed.",
                    card.StepNo.ToString(CultureInfo.InvariantCulture));

            await using var command = CreateCommand(connection, transaction,
                $"UPDATE mfg_job_cards SET status = 'InProgress', started_at = @now, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND status = 'Pending' AND {NotDeleted}");
            Add(command, "@now", NowText());
            Add(command, "@user", userId);
            Add(command, "@company", companyId.Trim());
            Add(command, "@id", FormatGuid(jobCardId));
            if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw StateError(card, "start");
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<JobTimeResult> RecordTimeAsync(string companyId, Guid jobCardId, decimal minutes, string? employeeName, string? notes, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (jobCardId == Guid.Empty) throw new ArgumentException("Job card is required.", nameof(jobCardId));
        if (minutes <= 0) throw new InvalidOperationException("Recorded minutes must be greater than zero.");
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.MfgJobCardsTable, jobCardId.ToString("D"));
            var card = await LoadJobCardAsync(connection, transaction, companyId, jobCardId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Job card was not found for this company.");
            var order = await LoadOrderHeaderAsync(connection, transaction, companyId, card.OrderId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Manufacturing order was not found for this company.");
            EnsurePeriodOpen(connection, transaction, companyId, order.DocDate);
            if (order.Status is not (MfgOrderStatuses.Confirmed or MfgOrderStatuses.InProcess))
                throw StageError(order, "record operation time");
            if (card.Status != JobCardStatuses.InProgress)
                throw StateError(card, "record time");

            var rate = await WorkCenterRateAsync(connection, transaction, card.WorkCenterId, cancellationToken).ConfigureAwait(false);
            var cost = decimal.Round(minutes / 60m * rate, 2, MidpointRounding.AwayFromZero);
            var seq = await NextEventSeqAsync(connection, transaction, order.Id, cancellationToken).ConfigureAwait(false);
            var documentNo = $"MO-{order.DocNo}-O{seq}";

            string? journalDocNo = null;
            if (cost > 0)
            {
                var companyGuid = ResolveCompanyGuid(connection, transaction, companyId);
                var wipAccount = PickAccount(connection, transaction, companyGuid, GlAccounts.WorkInProgress, GlAccounts.Inventory);
                var overheadAccount = PickAccount(connection, transaction, companyGuid, GlAccounts.AppliedManufacturingOverhead, GlAccounts.Cogs);
                var posted = GlPosting.PostInTransaction(connection, transaction, _provider,
                    new GlDocumentRequest(companyGuid, order.DocDate,
                        $"MFG operation {documentNo}", "MFG-OPER", order.Id.ToString("D") + "#" + seq, documentNo,
                        string.Empty, 1m, new List<GlLineRequest>
                        {
                            new(wipAccount, cost, 0m, NullIfBlank(order.CostCenter),
                                ProjectId: GlPosting.ResolveProjectIdByCode(connection, transaction, _provider, companyGuid, order.ProjectCode)),
                            new(overheadAccount, 0m, cost,
                                ProjectId: GlPosting.ResolveProjectIdByCode(connection, transaction, _provider, companyGuid, order.ProjectCode))
                        }),
                    userId);
                journalDocNo = posted.DocumentNumber;
            }

            await using (var entry = CreateCommand(connection, transaction,
                "INSERT INTO mfg_job_time (id, job_card_id, employee_name, minutes, cost_amount, journal_doc_no, notes, created_by) VALUES (@id, @card, @employee, @minutes, @cost, @journal, @notes, @user)"))
            {
                Add(entry, "@id", FormatGuid(Guid.NewGuid()));
                Add(entry, "@card", FormatGuid(jobCardId));
                Add(entry, "@employee", (object?)NullIfBlank(employeeName) ?? DBNull.Value);
                Add(entry, "@minutes", minutes);
                Add(entry, "@cost", cost);
                Add(entry, "@journal", (object?)journalDocNo ?? DBNull.Value);
                Add(entry, "@notes", (object?)NullIfBlank(notes) ?? DBNull.Value);
                Add(entry, "@user", userId);
                await entry.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var updateCard = CreateCommand(connection, transaction,
                $"UPDATE mfg_job_cards SET actual_minutes = actual_minutes + @minutes, operation_cost = operation_cost + @cost, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND status = 'InProgress' AND {NotDeleted}"))
            {
                Add(updateCard, "@minutes", minutes);
                Add(updateCard, "@cost", cost);
                Add(updateCard, "@user", userId);
                Add(updateCard, "@company", companyId.Trim());
                Add(updateCard, "@id", FormatGuid(jobCardId));
                if (await updateCard.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw StateError(card, "record time");
            }

            order.AccumulatedCost = decimal.Round(order.AccumulatedCost + cost, 2);
            order.WipBalance = decimal.Round(order.WipBalance + cost, 2);
            order.Status = MfgOrderStatuses.InProcess;
            await using (var updateOrder = CreateCommand(connection, transaction,
                $"UPDATE mfg_orders SET status = @status, accumulated_cost = @accumulated, wip_balance = @wip, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND {NotDeleted}"))
            {
                Add(updateOrder, "@status", order.Status);
                Add(updateOrder, "@accumulated", order.AccumulatedCost);
                Add(updateOrder, "@wip", order.WipBalance);
                Add(updateOrder, "@user", userId);
                Add(updateOrder, "@company", companyId.Trim());
                Add(updateOrder, "@id", FormatGuid(order.Id));
                if (await updateOrder.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Manufacturing order changed while recording operation time.");
            }

            await InsertEventAsync(connection, transaction, companyId, order, "Operation", order.DocDate, minutes, cost, journalDocNo,
                $"{documentNo} step {card.StepNo}", userId, cancellationToken, seq).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new JobTimeResult(jobCardId, minutes, cost, journalDocNo, order.WipBalance);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task CompleteJobCardAsync(string companyId, Guid jobCardId, decimal completedQty, decimal scrapQty, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (jobCardId == Guid.Empty) throw new ArgumentException("Job card is required.", nameof(jobCardId));
        if (completedQty < 0 || scrapQty < 0)
            throw new InvalidOperationException("Completed and scrap quantities cannot be negative.");
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.MfgJobCardsTable, jobCardId.ToString("D"));
            var card = await LoadJobCardAsync(connection, transaction, companyId, jobCardId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Job card was not found for this company.");
            var order = await LoadOrderHeaderAsync(connection, transaction, companyId, card.OrderId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Manufacturing order was not found for this company.");
            EnsurePeriodOpen(connection, transaction, companyId, order.DocDate);
            if (order.Status is not (MfgOrderStatuses.Confirmed or MfgOrderStatuses.InProcess))
                throw StageError(order, "complete a job card");
            if (card.Status != JobCardStatuses.InProgress)
                throw StateError(card, "complete");
            // Yield sequence (friend review): good output from the
            // previous completed step is this step's input. Scrap in an
            // earlier step can never reappear as completed quantity in a
            // later step, and completed + scrap must account for the
            // whole input — a silent remainder would vanish from both
            // yield and the Finish cap. Normal scrap cost remains in
            // WIP and is absorbed by the good units at Finish.
            var inputQty = card.PlannedQty;
            if (card.StepNo > 1)
            {
                await using var previous = CreateCommand(connection, transaction,
                    $"SELECT completed_qty FROM mfg_job_cards WHERE company_id = @company AND order_id = @order AND step_no = @step AND status = 'Completed' AND {NotDeleted}");
                Add(previous, "@company", companyId.Trim());
                Add(previous, "@order", FormatGuid(card.OrderId));
                Add(previous, "@step", card.StepNo - 1);
                var previousValue = await previous.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                if (previousValue is null or DBNull)
                    throw new AppError(ErrorCodes.JobCardSequenceViolation,
                        $"Job card step {card.StepNo} cannot complete before the previous step is completed.",
                        card.StepNo.ToString(CultureInfo.InvariantCulture));
                inputQty = Math.Min(inputQty,
                    Convert.ToDecimal(previousValue, CultureInfo.InvariantCulture));
            }
            if (completedQty + scrapQty > inputQty)
                throw new AppError(ErrorCodes.JobCardQtyExceedsPlanned,
                    $"Completed plus scrap quantity {completedQty + scrapQty} exceeds the input quantity {inputQty} on job card step {card.StepNo}.",
                    card.StepNo.ToString(CultureInfo.InvariantCulture),
                    (completedQty + scrapQty).ToString(CultureInfo.InvariantCulture),
                    inputQty.ToString(CultureInfo.InvariantCulture));
            if (completedQty + scrapQty < inputQty)
                throw new InvalidOperationException(
                    $"Job card step {card.StepNo} must account for the whole input quantity {inputQty}: " +
                    $"completed {completedQty} plus scrap {scrapQty} leaves {inputQty - completedQty - scrapQty} unexplained.");

            await using var command = CreateCommand(connection, transaction,
                $"UPDATE mfg_job_cards SET status = 'Completed', completed_qty = @completed, scrap_qty = @scrap, completed_at = @now, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND status = 'InProgress' AND {NotDeleted}");
            Add(command, "@completed", completedQty);
            Add(command, "@scrap", scrapQty);
            Add(command, "@now", NowText());
            Add(command, "@user", userId);
            Add(command, "@company", companyId.Trim());
            Add(command, "@id", FormatGuid(jobCardId));
            if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw StateError(card, "complete");
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<IReadOnlyList<JobTimeEntry>> GetTimeEntriesAsync(string companyId, Guid jobCardId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (jobCardId == Guid.Empty) throw new ArgumentException("Job card is required.", nameof(jobCardId));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            "SELECT t.id, t.job_card_id, t.employee_name, t.minutes, t.cost_amount, t.journal_doc_no, t.notes, t.created_by " +
            "FROM mfg_job_time t JOIN mfg_job_cards c ON c.id = t.job_card_id WHERE c.company_id = @company AND t.job_card_id = @card ORDER BY t.created_at, t.id");
        Add(command, "@company", companyId.Trim());
        Add(command, "@card", FormatGuid(jobCardId));
        var result = new List<JobTimeEntry>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new JobTimeEntry(
                ReadGuid(reader, 0), ReadGuid(reader, 1), ReadString(reader, 2),
                ReadDecimal(reader, 3), ReadDecimal(reader, 4), ReadString(reader, 5),
                ReadString(reader, 6), ReadString(reader, 7)));
        }
        return result;
    }

    // ------------------------------------------------------------------
    // Generation (shared with MfgOrderRepository.Confirm)
    // ------------------------------------------------------------------
    /// <summary>Creates the order's missing job cards from its BOM
    /// routing inside the caller's transaction. Idempotent per step:
    /// steps that already have a card are left untouched. Orders
    /// without a BOM or without routing steps get no cards.</summary>
    internal static async Task GenerateCardsInTransactionAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, MfgOrder order, string userId, CancellationToken cancellationToken)
    {
        if (order.BomId is not { } bomId) return;
        var notDeleted = provider == "PostgreSQL" ? "is_deleted = false" : "is_deleted = 0";

        var operations = new List<(Guid Id, int StepNo, Guid WorkCenterId, string Name, decimal Setup, decimal Run)>();
        using (var command = CreateCommand(connection, transaction,
            "SELECT id, step_no, work_center_id, operation_name, setup_minutes, run_minutes_per_unit FROM mfg_bom_operations WHERE bom_id = @bom ORDER BY step_no"))
        {
            Add(command, "@bom", FormatGuid(provider, bomId));
            using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                operations.Add((ReadGuid(reader, 0),
                    Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture),
                    ReadGuid(reader, 2), ReadString(reader, 3) ?? string.Empty,
                    ReadDecimal(reader, 4), ReadDecimal(reader, 5)));
            }
        }

        foreach (var operation in operations)
        {
            using var exists = CreateCommand(connection, transaction,
                $"SELECT COUNT(*) FROM mfg_job_cards WHERE order_id = @order AND step_no = @step AND {notDeleted}");
            Add(exists, "@order", FormatGuid(provider, order.Id));
            Add(exists, "@step", operation.StepNo);
            if (Convert.ToInt64(await exists.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) > 0)
                continue;

            var plannedMinutes = decimal.Round(operation.Setup + operation.Run * order.Qty, 2, MidpointRounding.AwayFromZero);
            using var insert = CreateCommand(connection, transaction,
                "INSERT INTO mfg_job_cards (id, company_id, order_id, bom_operation_id, step_no, work_center_id, operation_name, planned_qty, planned_minutes, status, created_by) " +
                "VALUES (@id, @company, @order, @bomOp, @step, @wc, @name, @qty, @minutes, 'Pending', @user)");
            Add(insert, "@id", FormatGuid(provider, Guid.NewGuid()));
            Add(insert, "@company", companyId.Trim());
            Add(insert, "@order", FormatGuid(provider, order.Id));
            Add(insert, "@bomOp", FormatGuid(provider, operation.Id));
            Add(insert, "@step", operation.StepNo);
            Add(insert, "@wc", FormatGuid(provider, operation.WorkCenterId));
            Add(insert, "@name", operation.Name);
            Add(insert, "@qty", order.Qty);
            Add(insert, "@minutes", plannedMinutes);
            Add(insert, "@user", userId);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Cancels the order's open job cards inside the caller's
    /// transaction (order cancel path).</summary>
    internal static async Task CancelCardsInTransactionAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, Guid orderId, string userId, CancellationToken cancellationToken)
    {
        var notDeleted = provider == "PostgreSQL" ? "is_deleted = false" : "is_deleted = 0";
        var now = provider == "PostgreSQL" ? "now()" : "datetime('now')";
        using var command = CreateCommand(connection, transaction,
            $"UPDATE mfg_job_cards SET status = 'Cancelled', updated_by = @user, updated_at = {now} WHERE company_id = @company AND order_id = @order AND status IN ('Pending','InProgress') AND {notDeleted}");
        Add(command, "@user", userId);
        Add(command, "@company", companyId.Trim());
        Add(command, "@order", FormatGuid(provider, orderId));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------
    // Loading helpers
    // ------------------------------------------------------------------
    private async Task<List<JobCard>> ReadJobCardsAsync(DbConnection connection, DbTransaction? transaction, string companyId, Guid orderId, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction,
            "SELECT c.id, c.order_id, o.doc_no, c.bom_operation_id, c.step_no, c.work_center_id, w.code, w.name, c.operation_name, " +
            "c.planned_qty, c.completed_qty, c.scrap_qty, c.planned_minutes, c.actual_minutes, c.operation_cost, c.status, c.started_at, c.completed_at, c.notes " +
            "FROM mfg_job_cards c JOIN mfg_orders o ON o.id = c.order_id JOIN mfg_work_centers w ON w.id = c.work_center_id " +
            $"WHERE c.company_id = @company AND c.order_id = @order AND c.{NotDeleted} ORDER BY c.step_no");
        Add(command, "@company", companyId.Trim());
        Add(command, "@order", FormatGuid(orderId));
        var result = new List<JobCard>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(ReadJobCard(reader));
        return result;
    }

    private async Task<JobCard?> LoadJobCardAsync(DbConnection connection, DbTransaction transaction, string companyId, Guid jobCardId, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction,
            "SELECT c.id, c.order_id, o.doc_no, c.bom_operation_id, c.step_no, c.work_center_id, w.code, w.name, c.operation_name, " +
            "c.planned_qty, c.completed_qty, c.scrap_qty, c.planned_minutes, c.actual_minutes, c.operation_cost, c.status, c.started_at, c.completed_at, c.notes " +
            "FROM mfg_job_cards c JOIN mfg_orders o ON o.id = c.order_id JOIN mfg_work_centers w ON w.id = c.work_center_id " +
            $"WHERE c.company_id = @company AND c.id = @id AND c.{NotDeleted}");
        Add(command, "@company", companyId.Trim());
        Add(command, "@id", FormatGuid(jobCardId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadJobCard(reader) : null;
    }

    private async Task<MfgOrder?> LoadOrderHeaderAsync(DbConnection connection, DbTransaction transaction, string companyId, Guid orderId, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction,
            $"SELECT id, doc_no, doc_date, item_code, qty, status, bom_id, cost_center, accumulated_cost, wip_balance, project_code FROM mfg_orders WHERE company_id = @company AND id = @id AND {NotDeleted}");
        Add(command, "@company", companyId.Trim());
        Add(command, "@id", FormatGuid(orderId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) return null;
        return new MfgOrder
        {
            Id = ReadGuid(reader, 0),
            DocNo = Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture),
            DocDate = ReadDate(reader, 2) ?? DateOnly.FromDateTime(AppClock.Today),
            ItemCode = ReadString(reader, 3) ?? string.Empty,
            Qty = ReadDecimal(reader, 4),
            Status = ReadString(reader, 5) ?? string.Empty,
            BomId = reader.IsDBNull(6) ? null : ReadGuid(reader, 6),
            CostCenter = ReadString(reader, 7),
            AccumulatedCost = ReadDecimal(reader, 8),
            WipBalance = ReadDecimal(reader, 9),
            ProjectCode = ReadString(reader, 10)
        };
    }

    private async Task<decimal> WorkCenterRateAsync(DbConnection connection, DbTransaction transaction, Guid workCenterId, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction,
            $"SELECT hourly_rate FROM mfg_work_centers WHERE id = @id AND {NotDeleted}");
        Add(command, "@id", FormatGuid(workCenterId));
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (value is null or DBNull)
            throw new AppError(ErrorCodes.WorkCenterNotFound,
                $"Work center '{workCenterId:D}' was not found for this company.", workCenterId.ToString("D"));
        return Convert.ToDecimal(value, CultureInfo.InvariantCulture);
    }

    private async Task<bool> ScalarExistsAsync(DbConnection connection, DbTransaction transaction, string sql, string companyId, Guid id, CancellationToken cancellationToken)
        => await ScalarCountAsync(connection, transaction, sql, companyId, id, cancellationToken).ConfigureAwait(false) > 0;

    private async Task<long> ScalarCountAsync(DbConnection connection, DbTransaction transaction, string sql, string companyId, Guid id, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction, sql);
        Add(command, "@company", companyId.Trim());
        Add(command, "@id", FormatGuid(id));
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    private async Task<long> ScalarCountAsync(DbConnection connection, DbTransaction transaction, string sql, Guid orderId, int stepNo, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction, sql);
        Add(command, "@id", FormatGuid(orderId));
        Add(command, "@step", stepNo);
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    private async Task<int> NextEventSeqAsync(DbConnection connection, DbTransaction transaction, Guid orderId, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction,
            "SELECT COALESCE(MAX(seq), 0) + 1 FROM mfg_production_events WHERE order_id = @order");
        Add(command, "@order", FormatGuid(orderId));
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    private async Task InsertEventAsync(DbConnection connection, DbTransaction transaction, string companyId, MfgOrder order,
        string eventType, DateOnly eventDate, decimal qty, decimal amount, string? journalDocNo, string? notes,
        string userId, CancellationToken cancellationToken, int seq)
    {
        await using var command = CreateCommand(connection, transaction,
            "INSERT INTO mfg_production_events (id, company_id, order_id, event_type, event_date, seq, qty, amount, journal_doc_no, notes, created_by) VALUES (@id, @company, @order, @type, @date, @seq, @qty, @amount, @journal, @notes, @user)");
        Add(command, "@id", FormatGuid(Guid.NewGuid()));
        Add(command, "@company", companyId.Trim());
        Add(command, "@order", FormatGuid(order.Id));
        Add(command, "@type", eventType);
        Add(command, "@date", eventDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add(command, "@seq", seq);
        Add(command, "@qty", qty);
        Add(command, "@amount", amount);
        Add(command, "@journal", (object?)journalDocNo ?? DBNull.Value);
        Add(command, "@notes", (object?)notes ?? DBNull.Value);
        Add(command, "@user", userId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private string PickAccount(DbConnection connection, DbTransaction transaction, Guid companyGuid, string preferred, string fallback)
        => GlPosting.TryResolveAccount(connection, transaction, _provider, companyGuid, preferred) is not null
            ? preferred
            : fallback;

    private void EnsurePeriodOpen(
        DbConnection connection, DbTransaction transaction, string companyCode, DateOnly date)
    {
        GlPosting.EnsureOpenPeriodForDate(
            connection, transaction, _provider, ResolveCompanyGuid(connection, transaction, companyCode), date);
    }

    private Guid ResolveCompanyGuid(DbConnection connection, DbTransaction transaction, string companyCode)
    {
        using var cmd = CreateCommand(connection, transaction,
            "SELECT company_id FROM companies WHERE company_code = @code");
        Add(cmd, "@code", companyCode.Trim());
        var value = cmd.ExecuteScalar();
        if (value is null or DBNull || !Guid.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out var guid) || guid == Guid.Empty)
            throw new InvalidOperationException($"Company '{companyCode.Trim()}' could not be resolved for GL posting.");
        return guid;
    }

    private static AppError StageError(MfgOrder order, string action)
        => new(ErrorCodes.MfgOrderStageInvalid,
            $"Manufacturing order '{order.DocNo}' cannot {action} in status '{order.Status}'.",
            order.DocNo.ToString(CultureInfo.InvariantCulture), order.Status);

    private static AppError StateError(JobCard card, string action)
        => new(ErrorCodes.JobCardStateInvalid,
            $"Job card step {card.StepNo} cannot {action} in status '{card.Status}'.",
            card.StepNo.ToString(CultureInfo.InvariantCulture), card.Status);

    private void BindWorkCenter(DbCommand command, string companyId, WorkCenter workCenter, string userId)
    {
        Add(command, "@id", FormatGuid(workCenter.Id));
        Add(command, "@company", companyId.Trim());
        Add(command, "@code", workCenter.Code.Trim());
        Add(command, "@name", workCenter.Name.Trim());
        Add(command, "@rate", workCenter.HourlyRate);
        Add(command, "@notes", (object?)NullIfBlank(workCenter.Notes) ?? DBNull.Value);
        Add(command, "@user", userId);
    }

    private static WorkCenter ReadWorkCenter(DbDataReader reader) => new()
    {
        Id = ReadGuid(reader, 0),
        Code = ReadString(reader, 1) ?? string.Empty,
        Name = ReadString(reader, 2) ?? string.Empty,
        HourlyRate = ReadDecimal(reader, 3),
        Notes = ReadString(reader, 4)
    };

    private static JobCard ReadJobCard(DbDataReader reader) => new()
    {
        Id = ReadGuid(reader, 0),
        OrderId = ReadGuid(reader, 1),
        OrderDocNo = Convert.ToInt32(reader.GetValue(2), CultureInfo.InvariantCulture),
        BomOperationId = reader.IsDBNull(3) ? null : ReadGuid(reader, 3),
        StepNo = Convert.ToInt32(reader.GetValue(4), CultureInfo.InvariantCulture),
        WorkCenterId = ReadGuid(reader, 5),
        WorkCenterCode = ReadString(reader, 6) ?? string.Empty,
        WorkCenterName = ReadString(reader, 7),
        OperationName = ReadString(reader, 8) ?? string.Empty,
        PlannedQty = ReadDecimal(reader, 9),
        CompletedQty = ReadDecimal(reader, 10),
        ScrapQty = ReadDecimal(reader, 11),
        PlannedMinutes = ReadDecimal(reader, 12),
        ActualMinutes = ReadDecimal(reader, 13),
        OperationCost = ReadDecimal(reader, 14),
        Status = ReadString(reader, 15) ?? JobCardStatuses.Pending,
        StartedAt = ReadString(reader, 16),
        CompletedAt = ReadString(reader, 17),
        Notes = ReadString(reader, 18)
    };

    private static string NowText() => AppClock.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

    private static void RequireCompany(string companyId)
    {
        if (string.IsNullOrWhiteSpace(companyId))
            throw new ArgumentException("Company is required.", nameof(companyId));
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private DbConnection CreateConnection() => _provider == "SQLite"
        ? new SqliteConnection(_connectionString)
        : new GuardedPgConnection(_connectionString);

    private static DbCommand CreateCommand(DbConnection connection, DbTransaction? transaction, string sql)
    {
        var command = connection.CreateCommand();
        if (transaction != null) command.Transaction = transaction;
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

    private object FormatGuid(Guid value) => FormatGuid(_provider, value);

    private static object FormatGuid(string provider, Guid value) => provider == "PostgreSQL" ? value : value.ToString("D");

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

    private static string? ReadString(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? null : Convert.ToString(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static decimal ReadDecimal(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? 0m : Convert.ToDecimal(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static DateOnly? ReadDate(DbDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal)) return null;
        var value = reader.GetValue(ordinal);
        return value switch
        {
            DateOnly d => d,
            DateTime dt => DateOnly.FromDateTime(dt),
            string s when s.Length >= 10 && DateOnly.TryParse(s[..10], CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null
        };
    }

    private static string NormalizeProvider(string provider) => provider.Trim().ToLowerInvariant() switch
    {
        "sqlite" or "sqlite3" => "SQLite",
        "postgres" or "postgresql" or "npgsql" => "PostgreSQL",
        _ => throw new NotSupportedException($"Unsupported database provider '{provider}'. Use SQLite or PostgreSQL.")
    };
}
