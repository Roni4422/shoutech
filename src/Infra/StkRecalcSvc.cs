using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Domain;
using ShouTech.Domain.Entities;

namespace ShouTech.Infrastructure;

/// <summary>
/// Recalculate Costs (Fix Phase Step 6, Phase B design section 1,
/// owner decision V2: posting-order valuation + on-demand
/// recalculation, the Al-Ameen regenerate-costs / ERPNext repost
/// pattern made manual and visible).
///
/// Replays item_stock_movements for the requested scope in
/// (movement_date, stock_movement_id) order through the same
/// ValuationMath the posting engine uses, rewriting the valuation
/// columns of every movement from the from-date onward, rebuilding
/// the layer queues and balances, and recording the job in
/// stock_revaluation_jobs with the total value delta. Receipt rates
/// are the movements' recorded actual costs; issues are re-valued
/// from the replayed balance/queue; linked sales returns re-enter at
/// the replayed rate of their original issue. Movements before the
/// from-date are read (to build the opening state) but never
/// rewritten, and the job refuses to run when an affected movement is in a
/// closed or uncovered fiscal period (INV-6004). GL entries of already-posted
/// documents are NOT restated — see docs/FIX_PHASE_STEP1.md flag F-2.
///
/// GL restatement (feat/recalc-costs-gl) closes flag F-2 without
/// breaking it: the original entries stay untouched, and the
/// recalculated VALUE DELTA is restated by new adjustment entries.
/// <see cref="PreviewAsync"/> runs the replay in a rolled-back
/// transaction and returns every cost change plus the adjustment each
/// item implies (inventory account vs COGS/adjustment account,
/// the pairing every stock-value posting uses). <see cref="ApplyAsync"/>
/// re-runs the replay, refuses to post when the fresh result differs
/// from the approved preview (INV-6017), and — inside the same
/// transaction as the stock restatement — persists the run record
/// (stock_revaluation_jobs + stock_revaluation_job_lines, migration
/// 127) and posts one balanced journal entry per adjusted item
/// through GlPosting (source STKREVAL / run id), so the run, its
/// lines, the stock values, and the GL adjustments commit or roll
/// back together. A bounded range is only coherent when no in-scope
/// movement exists after its end (INV-6018): the replay restates
/// valuation state through the latest movement, so a later movement
/// left at its old rate would corrupt the chain.
/// </summary>
public sealed class StockRecalculationService
{
    private readonly string _provider;
    private readonly string _connectionString;

    public StockRecalculationService(string provider, string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("A database connection string is required.", nameof(connectionString));
        _provider = NormalizeProvider(provider);
        _connectionString = connectionString;
    }

    private bool IsPg => _provider == "PostgreSQL";
    private string NotDeleted => IsPg ? "is_deleted = FALSE" : "is_deleted = 0";
    private string NowExpr => IsPg ? "now()" : "datetime('now')";

    public async Task<RecalculationResult> RecalculateAsync(
        string companyId, long? warehouseId, long? itemId,
        DateOnly fromDate, string? reason, string userId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(companyId))
            throw new ArgumentException("Company is required.", nameof(companyId));
        if (string.IsNullOrWhiteSpace(userId))
            throw new ArgumentException("User is required.", nameof(userId));
        var company = companyId.Trim();
        var jobId = Guid.NewGuid().ToString("D");
        var fromText = fromDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        await WriteJobAsync(jobId, company, warehouseId, itemId, fromText, reason,
            "Running", userId, null, 0, 0m, cancellationToken).ConfigureAwait(false);
        try
        {
            var (replayed, delta) = await ReplayAsync(company, warehouseId, itemId, fromDate, fromText, jobId, cancellationToken)
                .ConfigureAwait(false);
            await WriteJobAsync(jobId, company, warehouseId, itemId, fromText, reason,
                "Done", userId, AppClock.UtcNow, replayed, delta, cancellationToken).ConfigureAwait(false);
            return new RecalculationResult(jobId, replayed, delta);
        }
        catch (AppError ex)
        {
            await WriteJobFailedAsync(jobId, ex.Code + ": " + ex.Message, cancellationToken).ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            await WriteJobFailedAsync(jobId, ex.Message, cancellationToken).ConfigureAwait(false);
            throw new AppError(ErrorCodes.RecalculationFailed,
                "The Recalculate Costs job failed.", ex);
        }
    }

    // ------------------------------------------------------------------
    // Preview / apply with GL restatement (feat/recalc-costs-gl)
    // ------------------------------------------------------------------

    /// <summary>
    /// Dry-run of a range recalculation: replays the same engine inside
    /// a transaction that is rolled back, returning every cost change
    /// and the GL adjustment each item's change implies. Nothing is
    /// written — no movement, balance, job row, or journal entry. The
    /// range must cover every in-scope movement (INV-6018) and stay
    /// inside open fiscal periods (INV-6004), exactly as an approved
    /// run requires.
    /// </summary>
    public async Task<RecalculationPreview> PreviewAsync(
        string companyId, long? warehouseId, long? itemId,
        DateOnly fromDate, DateOnly toDate, CancellationToken cancellationToken = default)
    {
        var company = RequireCompany(companyId);
        RequireRange(fromDate, toDate);
        var fromText = DateText(fromDate);
        var toText = DateText(toDate);
        var probeJobId = Guid.NewGuid().ToString("D");
        var details = new List<KeyDetail>();

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var rolledBack = false;
        try
        {
            var (replayed, delta) = await ReplayCoreAsync(connection, transaction, company,
                warehouseId, itemId, fromDate, fromText, probeJobId, toText, details, cancellationToken)
                .ConfigureAwait(false);
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            rolledBack = true;
            return BuildPreview(fromDate, toDate, replayed, delta, details);
        }
        catch
        {
            if (!rolledBack)
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Approved run: replays the range, verifies the fresh result
    /// matches <paramref name="approvedPreview"/> exactly (INV-6017 —
    /// the data moved after the preview; nothing posts), then, inside
    /// the SAME transaction, completes the run record, persists its
    /// cost-change lines, and posts one balanced journal entry per
    /// adjusted item through the central GlPosting engine (source
    /// STKREVAL, source id = run id + item), so the stock
    /// restatement, its run record, and its GL adjustments commit or
    /// roll back together. Each entry's lines and the job lines carry
    /// the run id — the audit link back to this run.
    /// </summary>
    public async Task<RecalculationApplyResult> ApplyAsync(
        string companyId, long? warehouseId, long? itemId,
        DateOnly fromDate, DateOnly toDate, string? reason, string userId,
        DateOnly entryDate, RecalculationPreview approvedPreview,
        CancellationToken cancellationToken = default)
    {
        var company = RequireCompany(companyId);
        if (string.IsNullOrWhiteSpace(userId))
            throw new ArgumentException("User is required.", nameof(userId));
        ArgumentNullException.ThrowIfNull(approvedPreview);
        RequireRange(fromDate, toDate);
        if (approvedPreview.FromDate != fromDate || approvedPreview.ToDate != toDate)
            throw new AppError(ErrorCodes.RecalculationChangedSincePreview,
                "The approved preview covers a different date range than this run.");
        var fromText = DateText(fromDate);
        var toText = DateText(toDate);
        var jobId = Guid.NewGuid().ToString("D");

        await WriteJobAsync(jobId, company, warehouseId, itemId, fromText, reason,
            "Running", userId, null, 0, 0m, cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = CreateConnection();
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var details = new List<KeyDetail>();
                var (replayed, delta) = await ReplayCoreAsync(connection, transaction, company,
                    warehouseId, itemId, fromDate, fromText, jobId, toText, details, cancellationToken)
                    .ConfigureAwait(false);
                EnsureMatchesPreview(approvedPreview, replayed, delta, details);

                var adjustments = BuildAdjustments(details);
                var posted = new List<RecalcPostedEntry>();
                var entryByItem = new Dictionary<long, Guid>();
                if (adjustments.Count > 0)
                {
                    var companyGuid = await ResolveCompanyGuidAsync(connection, transaction, company, cancellationToken)
                        .ConfigureAwait(false);
                    if (companyGuid == Guid.Empty)
                        throw new AppError(ErrorCodes.RecalculationFailed,
                            "The company has no chart identity to post adjustments against.");
                    var currency = FxRates.ResolveBaseCurrencyByCode(connection, transaction, _provider, company)
                        ?? string.Empty;
                    foreach (var adjustment in adjustments)
                    {
                        var result = GlPosting.PostInTransaction(connection, transaction, _provider,
                            BuildAdjustmentRequest(companyGuid, entryDate, currency, jobId, adjustment), userId);
                        posted.Add(new RecalcPostedEntry(adjustment.ItemId, adjustment.ItemCode,
                            result.JournalEntryId, result.DocumentNumber));
                        entryByItem[adjustment.ItemId] = result.JournalEntryId;
                    }
                }

                await WriteJobLinesInTxAsync(connection, transaction, jobId, company, details, entryByItem, cancellationToken)
                    .ConfigureAwait(false);
                await CompleteJobInTxAsync(connection, transaction, jobId, toText, replayed, delta,
                    posted.Select(p => p.JournalEntryId), cancellationToken).ConfigureAwait(false);

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new RecalculationApplyResult(jobId, replayed, delta, posted);
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }
        catch (AppError ex)
        {
            await WriteJobFailedAsync(jobId, ex.Code + ": " + ex.Message, cancellationToken).ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            await WriteJobFailedAsync(jobId, ex.Message, cancellationToken).ConfigureAwait(false);
            throw new AppError(ErrorCodes.RecalculationFailed,
                "The Recalculate Costs job failed.", ex);
        }
    }

    /// <summary>
    /// The window's default range: the open fiscal period containing
    /// today (else the nearest open period), falling back to the
    /// calendar year-to-date when the company runs without fiscal
    /// setup. Read-only.
    /// </summary>
    public async Task<(DateOnly From, DateOnly To)> GetOpenPeriodRangeAsync(
        string companyId, CancellationToken cancellationToken = default)
    {
        var company = RequireCompany(companyId);
        var today = DateOnly.FromDateTime(AppClock.Today);
        var fallback = (new DateOnly(today.Year, 1, 1), today);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var companyGuid = await ResolveCompanyGuidAsync(connection, null, company, cancellationToken).ConfigureAwait(false);
        if (companyGuid == Guid.Empty)
            return fallback;

        await using var cmd = CreateCommand(connection, null, $"""
            SELECT fp.start_date, fp.end_date FROM fiscal_periods fp
            JOIN fiscal_years fy ON fy.fiscal_year_id = fp.fiscal_year_id
            WHERE fp.company_id = @company AND fp.status = 'OPEN'
              AND fy.is_closed = {(IsPg ? "FALSE" : "0")}
            ORDER BY CASE WHEN fp.start_date <= @today AND fp.end_date >= @today THEN 0
                          WHEN fp.start_date > @today THEN 1 ELSE 2 END,
                     fp.start_date
            LIMIT 1
            """);
        Add(cmd, "@company", IsPg ? (object)companyGuid : companyGuid.ToString("D"));
        Add(cmd, "@today", IsPg
            ? (object)DateTime.SpecifyKind(today.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc)
            : DateText(today));
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            && DateOnly.TryParseExact(NormalizeDateText(reader.GetValue(0)), "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var from)
            && DateOnly.TryParseExact(NormalizeDateText(reader.GetValue(1)), "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var to))
            return (from, to);
        return fallback;
    }

    /// <summary>One changed (warehouse, item) key of a replay:
    /// the raw item the preview rows, the GL adjustments, and the
    /// persisted job lines are all built from.</summary>
    private sealed record KeyDetail(
        long WarehouseId, long ItemId, string ItemCode, string ItemName,
        string? AccInventory, string? AccCogs,
        decimal QtyOnHand, decimal OldAvgCost, decimal NewAvgCost,
        decimal OldValue, decimal NewValue)
    {
        public decimal ValueDelta => NewValue - OldValue;

        public RecalcCostChange ToChange() => new(
            WarehouseId, ItemId, ItemCode, ItemName,
            QtyOnHand, OldAvgCost, NewAvgCost, OldValue, NewValue, ValueDelta);
    }

    private static RecalculationPreview BuildPreview(
        DateOnly fromDate, DateOnly toDate, int replayed, decimal delta, List<KeyDetail> details)
    {
        var changes = details.Select(d => d.ToChange()).ToList();
        return new RecalculationPreview(fromDate, toDate, replayed, delta, changes, BuildAdjustments(details));
    }

    /// <summary>
    /// The GL adjustment per item: its cost changes across all
    /// warehouses summed, restated between the item's inventory
    /// account (acc_inventory, else 1203) and its COGS/adjustment
    /// account (acc_cogs, else 401) — the pairing every stock-value
    /// posting in the system uses. Zero-delta items get no entry:
    /// no adjustment without a matching shown cost change.
    /// </summary>
    private static List<RecalcAdjustment> BuildAdjustments(List<KeyDetail> details) => details
        .GroupBy(d => d.ItemId)
        .Select(g =>
        {
            var first = g.First();
            return new RecalcAdjustment(
                g.Key, first.ItemCode, first.ItemName,
                string.IsNullOrWhiteSpace(first.AccInventory) ? GlAccounts.Inventory : first.AccInventory.Trim(),
                string.IsNullOrWhiteSpace(first.AccCogs) ? GlAccounts.Cogs : first.AccCogs.Trim(),
                g.Sum(d => d.ValueDelta));
        })
        .Where(a => a.Amount != 0m)
        .OrderBy(a => a.ItemCode, StringComparer.OrdinalIgnoreCase)
        .ToList();

    /// <summary>
    /// The approval guard: the fresh replay must reproduce the
    /// approved preview exactly — same replay count, same total, same
    /// per-key quantity / new cost / new value / delta. Any drift
    /// means the data moved after the preview (INV-6017) and nothing
    /// may post against stale figures.
    /// </summary>
    private static void EnsureMatchesPreview(
        RecalculationPreview approved, int replayed, decimal delta, List<KeyDetail> details)
    {
        var fresh = details.Select(d => d.ToChange()).ToList();
        var matches = approved.MovementsReplayed == replayed
            && approved.TotalDelta == delta
            && approved.Changes.Count == fresh.Count
            && approved.Changes.All(a => fresh.Any(f =>
                f.WarehouseId == a.WarehouseId && f.ItemId == a.ItemId
                && f.QtyOnHand == a.QtyOnHand && f.NewAvgCost == a.NewAvgCost
                && f.NewValue == a.NewValue && f.ValueDelta == a.ValueDelta));
        if (!matches)
            throw new AppError(ErrorCodes.RecalculationChangedSincePreview,
                "Stock data changed after the preview was calculated, so nothing was posted.");
    }

    /// <summary>
    /// One item's adjustment as a GlPosting request: a value gain
    /// debits inventory and credits the offset account; a loss
    /// reverses the pair. The source identity (STKREVAL / run id +
    /// item) makes the entry unique per run and item and is
    /// the audit link back to the recalculation run.
    /// </summary>
    private static GlDocumentRequest BuildAdjustmentRequest(
        Guid companyGuid, DateOnly entryDate, string currencyCode, string jobId, RecalcAdjustment adjustment)
    {
        var amount = Math.Abs(adjustment.Amount);
        var note = $"Recalculation run {jobId}";
        var lines = adjustment.Amount > 0
            ? new[]
              {
                  new GlLineRequest(adjustment.InventoryAccountCode, amount, 0m, null, note),
                  new GlLineRequest(adjustment.OffsetAccountCode, 0m, amount, null, note)
              }
            : new[]
              {
                  new GlLineRequest(adjustment.OffsetAccountCode, amount, 0m, null, note),
                  new GlLineRequest(adjustment.InventoryAccountCode, 0m, amount, null, note)
              };
        return new GlDocumentRequest(
            companyGuid, entryDate,
            $"Stock cost revaluation {adjustment.ItemCode} - run {jobId}",
            "STKREVAL",
            jobId + ":" + adjustment.ItemId.ToString(CultureInfo.InvariantCulture),
            $"RCV-{jobId[..8]}-{adjustment.ItemCode}",
            currencyCode, 1m, lines);
    }

    private async Task WriteJobLinesInTxAsync(
        DbConnection connection, DbTransaction transaction, string jobId, string company,
        List<KeyDetail> details, IReadOnlyDictionary<long, Guid> entryByItem, CancellationToken ct)
    {
        foreach (var d in details)
        {
            await using var cmd = CreateCommand(connection, transaction, """
                INSERT INTO stock_revaluation_job_lines
                    (job_id, company_id, warehouse_id, item_id, qty_on_hand,
                     old_avg_cost, new_avg_cost, old_value, new_value, value_delta, journal_entry_id)
                VALUES (@id, @c, @w, @m, @qty, @oldAvg, @newAvg, @oldVal, @newVal, @delta, @entry)
                """);
            Add(cmd, "@id", jobId);
            Add(cmd, "@c", company);
            Add(cmd, "@w", d.WarehouseId);
            Add(cmd, "@m", d.ItemId);
            Add(cmd, "@qty", d.QtyOnHand);
            Add(cmd, "@oldAvg", d.OldAvgCost);
            Add(cmd, "@newAvg", d.NewAvgCost);
            Add(cmd, "@oldVal", d.OldValue);
            Add(cmd, "@newVal", d.NewValue);
            Add(cmd, "@delta", d.ValueDelta);
            Add(cmd, "@entry", entryByItem.TryGetValue(d.ItemId, out var entry)
                ? (object)entry.ToString("D") : DBNull.Value);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    private async Task CompleteJobInTxAsync(
        DbConnection connection, DbTransaction transaction, string jobId, string toText,
        int replayed, decimal delta, IEnumerable<Guid> entryIds, CancellationToken ct)
    {
        var ids = entryIds.Select(e => e.ToString("D")).ToList();
        await using var cmd = CreateCommand(connection, transaction, $"""
            UPDATE stock_revaluation_jobs
            SET status = 'Done', completed_at = {NowExpr}, movements_replayed = @replayed,
                value_delta = @delta, to_date = @to, gl_entry_ids = @ids
            WHERE job_id = @id
            """);
        Add(cmd, "@replayed", replayed);
        Add(cmd, "@delta", delta);
        Add(cmd, "@to", toText);
        Add(cmd, "@ids", ids.Count > 0 ? (object)string.Join(",", ids) : DBNull.Value);
        Add(cmd, "@id", jobId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Range coherence guard: the replay restates valuation state
    /// through the LATEST movement of every in-scope key, so a bounded
    /// run is only meaningful when no in-scope movement exists after
    /// the range end — otherwise that later movement would be left
    /// valued on the pre-recalculation chain (INV-6018).
    /// </summary>
    private async Task EnsureNoMovementsAfterAsync(
        DbConnection connection, DbTransaction transaction, string company,
        long? warehouseFilter, long? itemFilter, string toText, CancellationToken ct)
    {
        await using var cmd = CreateCommand(connection, transaction, $"""
            SELECT MAX(movement_date) FROM item_stock_movements
            WHERE company_id = @c AND {NotDeleted}
              AND (@w IS NULL OR warehouse_id = @w) AND (@m IS NULL OR item_id = @m)
            """);
        Add(cmd, "@c", company);
        Add(cmd, "@w", (object?)warehouseFilter ?? DBNull.Value);
        Add(cmd, "@m", (object?)itemFilter ?? DBNull.Value);
        var latest = NormalizeDateText(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
        if (latest.Length > 0 && string.CompareOrdinal(latest, toText) > 0)
            throw new AppError(ErrorCodes.RecalculationMovementsAfterRange,
                $"Stock movements exist after the range end date (latest movement '{latest}'), so this range cannot be recalculated on its own.",
                latest);
    }

    private async Task<Guid> ResolveCompanyGuidAsync(
        DbConnection connection, DbTransaction? transaction, string company, CancellationToken ct)
    {
        await using var cmd = CreateCommand(connection, transaction,
            "SELECT company_id FROM companies WHERE company_code = @c LIMIT 1");
        Add(cmd, "@c", company);
        var value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value is not null and not DBNull
            && Guid.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out var guid)
            ? guid : Guid.Empty;
    }

    private static string RequireCompany(string companyId)
    {
        if (string.IsNullOrWhiteSpace(companyId))
            throw new ArgumentException("Company is required.", nameof(companyId));
        return companyId.Trim();
    }

    private static void RequireRange(DateOnly fromDate, DateOnly toDate)
    {
        if (toDate < fromDate)
            throw new ArgumentException("The range end date cannot precede its start date.", nameof(toDate));
    }

    private static string DateText(DateOnly date) =>
        date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static bool ToFlag(object? value) => value switch
    {
        null or DBNull => false,
        bool b => b,
        string s => s == "1" || string.Equals(s, "true", StringComparison.OrdinalIgnoreCase),
        _ => Convert.ToDecimal(value, CultureInfo.InvariantCulture) != 0m
    };

    private async Task WriteJobFailedAsync(string jobId, string error, CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(CancellationToken.None).ConfigureAwait(false);
        await using var cmd = CreateCommand(connection, null,
            $"UPDATE stock_revaluation_jobs SET status = 'Failed', completed_at = {NowExpr}, error = @error WHERE job_id = @id");
        Add(cmd, "@error", error);
        Add(cmd, "@id", jobId);
        await cmd.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private async Task WriteJobAsync(
        string jobId, string company, long? warehouseId, long? itemId, string fromText,
        string? reason, string status, string userId, DateTime? completedAt,
        int replayed, decimal delta, CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = CreateCommand(connection, null, """
            INSERT INTO stock_revaluation_jobs
                (job_id, company_id, warehouse_id, item_id, from_date, reason, status, created_by, movements_replayed, value_delta)
            VALUES (@id, @c, @w, @m, @from, @reason, @status, @user, @replayed, @delta)
            ON CONFLICT (job_id) DO UPDATE SET status = EXCLUDED.status,
                movements_replayed = EXCLUDED.movements_replayed, value_delta = EXCLUDED.value_delta
            """);
        // SQLite supports the same ON CONFLICT upsert syntax.
        Add(cmd, "@id", jobId);
        Add(cmd, "@c", company);
        Add(cmd, "@w", (object?)warehouseId ?? DBNull.Value);
        Add(cmd, "@m", (object?)itemId ?? DBNull.Value);
        Add(cmd, "@from", fromText);
        Add(cmd, "@reason", (object?)reason ?? DBNull.Value);
        Add(cmd, "@status", status);
        Add(cmd, "@user", userId);
        Add(cmd, "@replayed", replayed);
        Add(cmd, "@delta", delta);
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (completedAt is not null && status == "Done")
        {
            await using var done = CreateCommand(connection, null,
                $"UPDATE stock_revaluation_jobs SET completed_at = {NowExpr} WHERE job_id = @id");
            Add(done, "@id", jobId);
            await done.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    // ------------------------------------------------------------------
    // Replay
    // ------------------------------------------------------------------
    private sealed record MovementRow(
        long Id, string Date, string Type, string DocNo,
        decimal QtyIn, decimal QtyOut, decimal UnitCost, decimal CostAmount);

    private async Task<(int Replayed, decimal Delta)> ReplayAsync(
        string company, long? warehouseFilter, long? itemFilter,
        DateOnly fromDate, string fromText, string jobId, CancellationToken ct)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            var result = await ReplayCoreAsync(connection, transaction, company, warehouseFilter,
                itemFilter, fromDate, fromText, jobId, null, null, ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return result;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// The replay itself, inside the caller's transaction: the period
    /// guard, the optional range-end guard (INV-6018), the per-key
    /// replay, and the item-card refresh. When
    /// <paramref name="details"/> is supplied it collects one
    /// cost-change detail per changed (warehouse, item) key — the
    /// data the preview shows and the approved run persists. The
    /// caller owns commit/rollback.
    /// </summary>
    private async Task<(int Replayed, decimal Delta)> ReplayCoreAsync(
        DbConnection connection, DbTransaction transaction, string company,
        long? warehouseFilter, long? itemFilter,
        DateOnly fromDate, string fromText, string jobId, string? toText,
        List<KeyDetail>? details, CancellationToken ct)
    {
            await EnsurePeriodOpenAsync(connection, transaction, company, warehouseFilter, itemFilter, fromDate, fromText, ct).ConfigureAwait(false);
            if (toText is not null)
                await EnsureNoMovementsAfterAsync(connection, transaction, company, warehouseFilter, itemFilter, toText, ct).ConfigureAwait(false);

            // Cross-warehouse / cross-key lookups the per-key replay
            // needs: transfer-in rates (the matching transfer-out's
            // replayed rate is unknowable per-key, so the recorded
            // out rate is used — engine-written rows carry it as their
            // valuation rate) and return-document originals.
            var transferOutRates = await LoadTransferOutRatesAsync(connection, transaction, company, ct).ConfigureAwait(false);
            var originalDocByReturnDoc = await LoadOriginalDocsAsync(connection, transaction, company, ct).ConfigureAwait(false);
            var stockReversalDocs = await LoadStockReversalDocsAsync(connection, transaction, company, ct).ConfigureAwait(false);

            var keys = new List<(long WarehouseId, long ItemId)>();
            await using (var cmd = CreateCommand(connection, transaction, $"""
                SELECT DISTINCT warehouse_id, item_id FROM item_stock_movements
                WHERE company_id = @c AND {NotDeleted}
                  AND (@w IS NULL OR warehouse_id = @w) AND (@m IS NULL OR item_id = @m)
                ORDER BY warehouse_id, item_id
                """))
            {
                Add(cmd, "@c", company);
                Add(cmd, "@w", (object?)warehouseFilter ?? DBNull.Value);
                Add(cmd, "@m", (object?)itemFilter ?? DBNull.Value);
                await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                    keys.Add((Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                              Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture)));
            }

            var totalReplayed = 0;
            var totalDelta = 0m;
            var touchedItems = new HashSet<long>();
            foreach (var (warehouseId, itemId) in keys)
            {
                var (replayed, delta, detail) = await ReplayKeyAsync(connection, transaction, company,
                    warehouseId, itemId, fromText, jobId, transferOutRates, originalDocByReturnDoc,
                    stockReversalDocs, ct)
                    .ConfigureAwait(false);
                totalReplayed += replayed;
                totalDelta += delta;
                if (replayed > 0) touchedItems.Add(itemId);
                if (detail is not null) details?.Add(detail);
            }

            foreach (var itemId in touchedItems)
                await RefreshItemCardAsync(connection, transaction, company, itemId, ct).ConfigureAwait(false);

            return (totalReplayed, totalDelta);
    }

    private async Task<(int Replayed, decimal Delta, KeyDetail? Detail)> ReplayKeyAsync(
        DbConnection connection, DbTransaction transaction, string company,
        long warehouseId, long itemId, string fromText, string jobId,
        IReadOnlyDictionary<(string DocNo, long ItemId), decimal> transferOutRates,
        IReadOnlyDictionary<string, string> originalDocByReturnDoc,
        IReadOnlySet<string> stockReversalDocs,
        CancellationToken ct)
    {
        // Method + card fallbacks for this item, plus the identity
        // the preview/apply flow reports (code, name, GL accounts) and
        // the service / non-stock flags.
        string method = ValuationMath.WeightedAvg;
        decimal standardCost = 0m, lastPurchase = 0m, cardAvg = 0m;
        string itemCode = string.Empty, itemName = string.Empty;
        string? accInventory = null, accCogs = null;
        var isService = false;
        var isStocked = true;
        await using (var cmd = CreateCommand(connection, transaction, $"""
            SELECT cost_method, standard_cost, last_purchase_cost, avg_cost,
                   code, name, acc_inventory, acc_cogs, is_service, is_stocked FROM items
            WHERE item_id = @m AND {NotDeleted} LIMIT 1
            """))
        {
            Add(cmd, "@m", itemId);
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                method = ValuationMath.NormalizeMethod(ValuationText.ToText(reader.GetValue(0)));
                standardCost = ValuationText.ToDecimal(reader.GetValue(1));
                lastPurchase = ValuationText.ToDecimal(reader.GetValue(2));
                cardAvg = ValuationText.ToDecimal(reader.GetValue(3));
                itemCode = ValuationText.ToText(reader.GetValue(4)) ?? string.Empty;
                itemName = ValuationText.ToText(reader.GetValue(5)) ?? string.Empty;
                accInventory = ValuationText.ToText(reader.GetValue(6));
                accCogs = ValuationText.ToText(reader.GetValue(7));
                isService = ToFlag(reader.GetValue(8));
                isStocked = ToFlag(reader.GetValue(9));
            }
        }

        // Standing service-item rule: a service or non-stock
        // item is sellable/purchasable but NEVER stock — it takes
        // no part in valuation, so the replay (and with it the preview
        // and the GL restatement) skips it entirely.
        if (isService || !isStocked) return (0, 0m, null);

        var movements = new List<MovementRow>();
        await using (var cmd = CreateCommand(connection, transaction, $"""
            SELECT stock_movement_id, movement_date, movement_type, document_no, qty_in, qty_out, unit_cost,
                   COALESCE(cost_amount, 0)
            FROM item_stock_movements
            WHERE company_id = @c AND warehouse_id = @w AND item_id = @m AND {NotDeleted}
            ORDER BY movement_date, stock_movement_id
            """))
        {
            Add(cmd, "@c", company);
            Add(cmd, "@w", warehouseId);
            Add(cmd, "@m", itemId);
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                movements.Add(new MovementRow(
                    Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                    NormalizeDateText(reader.GetValue(1)),
                    ValuationText.ToText(reader.GetValue(2)) ?? string.Empty,
                    ValuationText.ToText(reader.GetValue(3)) ?? string.Empty,
                    ValuationText.ToDecimal(reader.GetValue(4)),
                    ValuationText.ToDecimal(reader.GetValue(5)),
                    ValuationText.ToDecimal(reader.GetValue(6)),
                    ValuationText.ToDecimal(reader.GetValue(7))));
            }
        }
        if (movements.Count == 0) return (0, 0m, null);

        decimal balanceBefore = 0m;
        decimal qtyBefore = 0m;
        await using (var cmd = CreateCommand(connection, transaction, $"""
            SELECT COALESCE(stock_value, 0), COALESCE(available_qty, 0) FROM item_stock_balances
            WHERE company_id = @c AND warehouse_id = @w AND item_id = @m AND {NotDeleted} LIMIT 1
            """))
        {
            Add(cmd, "@c", company);
            Add(cmd, "@w", warehouseId);
            Add(cmd, "@m", itemId);
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                balanceBefore = ValuationText.ToDecimal(reader.GetValue(0));
                qtyBefore = ValuationText.ToDecimal(reader.GetValue(1));
            }
        }

        var state = new ValuationState();
        // A balance imported/seeded without movement history is an
        // opening position, not an error to erase: replay starts from
        // (recorded balance - recorded movement net) so recalculation
        // restates valuation without zeroing real opening stock.
        var openingQty = qtyBefore - movements.Sum(m => m.QtyIn - m.QtyOut);
        var openingValue = balanceBefore - movements.Sum(m => m.CostAmount);
        if (openingQty != 0m || openingValue != 0m)
        {
            state.Quantity = openingQty;
            state.Value = openingValue;
            if (ValuationMath.UsesLayers(method) && openingQty != 0m)
                state.Layers.Add(new CostLayerState
                {
                    LayerId = 0,
                    LayerDate = movements[0].Date,
                    QtyIn = Math.Max(openingQty, 0m),
                    QtyRemaining = openingQty,
                    UnitCost = openingQty != 0m
                        ? ValuationMath.RoundRate(openingValue / openingQty) : 0m
                });
        }
        // Replayed issue rates per document (for linked returns).
        var issueRateByDoc = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var replayed = 0;

        foreach (var movement in movements)
        {
            var inScope = string.CompareOrdinal(movement.Date, fromText) >= 0;
            decimal valuationRate, costAmount;
            var usedFallback = false;

            if (movement.QtyIn > 0 && movement.QtyOut > 0)
                continue; // a movement is one-sided by construction; skip corrupt rows untouched
            if (movement.QtyIn > 0)
            {
                var rate = ReplayReceiptRate(movement, itemId, method, standardCost, state,
                    transferOutRates, originalDocByReturnDoc, issueRateByDoc);
                var outcome = ValuationMath.Receipt(state, method, movement.QtyIn, rate, movement.Date);
                valuationRate = outcome.ValuationRate;
                costAmount = outcome.CostAmount;
                if (stockReversalDocs.Contains(movement.DocNo))
                {
                    // A stock-document reversal receipt entered at the
                    // original issue's exact cost; replay must keep
                    // that value, not re-price it (standard cost /
                    // current rate would undo the reversal's netting).
                    var exact = ValuationMath.RoundMoney(Math.Abs(movement.CostAmount));
                    state.Value += exact - outcome.CostAmount;
                    valuationRate = ValuationMath.RoundRate(exact / movement.QtyIn);
                    costAmount = exact;
                }
            }
            else if (movement.QtyOut > 0)
            {
                var nonLayerRate = method switch
                {
                    ValuationMath.Standard => standardCost,
                    ValuationMath.LastPurchase => lastPurchase > 0 ? lastPurchase
                        : state.DisplayRate > 0 ? state.DisplayRate : Fallback(cardAvg, lastPurchase, standardCost, state),
                    _ => state.DisplayRate > 0 ? state.DisplayRate : Fallback(cardAvg, lastPurchase, standardCost, state)
                };
                var consumeNewest = movement.Type is "CNT" or "COUNT_CLOSE";
                var outcome = ValuationMath.Issue(state, method, movement.QtyOut, nonLayerRate,
                    Fallback(cardAvg, lastPurchase, standardCost, state), movement.Date, consumeNewest);
                valuationRate = outcome.ValuationRate;
                costAmount = -outcome.CostAmount;
                usedFallback = outcome.UsedFallback;
                if (stockReversalDocs.Contains(movement.DocNo))
                {
                    // A stock-document reversal issue removed exactly
                    // the original receipt's cost (IssueCostAmount);
                    // replay keeps that exact value instead of
                    // re-pricing the issue at the replayed average.
                    var exact = ValuationMath.RoundMoney(Math.Abs(movement.CostAmount));
                    state.Value += outcome.CostAmount - exact;
                    valuationRate = ValuationMath.RoundRate(exact / movement.QtyOut);
                    costAmount = -exact;
                }
                issueRateByDoc[movement.DocNo] = valuationRate;
            }
            else
            {
                continue;
            }

            if (!inScope) continue;
            replayed++;
            await using var upd = CreateCommand(connection, transaction, $"""
                UPDATE item_stock_movements
                SET valuation_rate = @rate, cost_amount = @costAmt,
                    balance_qty_after = @balQty, stock_value_after = @stockVal,
                    valuation_method = @method, repost_batch_id = @job
                    {(movement.QtyOut > 0 ? ", unit_cost = @rate" : "")}
                WHERE stock_movement_id = @id
                """);
            Add(upd, "@rate", valuationRate);
            Add(upd, "@costAmt", costAmount);
            Add(upd, "@balQty", state.Quantity);
            Add(upd, "@stockVal", state.Value);
            Add(upd, "@method", usedFallback ? method + "-Fallback" : method);
            Add(upd, "@job", jobId);
            Add(upd, "@id", movement.Id);
            await upd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        if (replayed == 0) return (0, 0m, null);

        // Rebuild the balance + layer queue from the replayed end state.
        var displayRate = state.Quantity > 0 ? ValuationMath.RoundRate(state.Value / state.Quantity) : 0m;
        await using (var cmd = CreateCommand(connection, transaction, $"""
            INSERT INTO item_stock_balances
                (company_id, warehouse_id, item_id, available_qty, reserved_qty, average_cost, last_cost, stock_value, last_updated)
            VALUES (@c, @w, @m, @qty, 0, @avg, @avg, @val, {NowExpr})
            ON CONFLICT (company_id, warehouse_id, item_id)
            DO UPDATE SET available_qty = @qty, average_cost = @avg, stock_value = @val, last_updated = {NowExpr}
            """))
        {
            Add(cmd, "@c", company);
            Add(cmd, "@w", warehouseId);
            Add(cmd, "@m", itemId);
            Add(cmd, "@qty", state.Quantity);
            Add(cmd, "@avg", displayRate);
            Add(cmd, "@val", state.Value);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        if (ValuationMath.UsesLayers(method))
        {
            await using (var del = CreateCommand(connection, transaction,
                "DELETE FROM stock_cost_layers WHERE company_id = @c AND warehouse_id = @w AND item_id = @m"))
            {
                Add(del, "@c", company);
                Add(del, "@w", warehouseId);
                Add(del, "@m", itemId);
                await del.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            foreach (var layer in state.Layers.Where(l => l.QtyRemaining != 0))
            {
                await using var ins = CreateCommand(connection, transaction, IsPg
                    ? "INSERT INTO stock_cost_layers (company_id, warehouse_id, item_id, source_movement_id, layer_date, qty_in, qty_remaining, unit_cost, is_open) VALUES (@c, @w, @m, NULL, @date, @qin, @rem, @cost, TRUE)"
                    : "INSERT INTO stock_cost_layers (company_id, warehouse_id, item_id, source_movement_id, layer_date, qty_in, qty_remaining, unit_cost, is_open) VALUES (@c, @w, @m, NULL, @date, @qin, @rem, @cost, 1)");
                Add(ins, "@c", company);
                Add(ins, "@w", warehouseId);
                Add(ins, "@m", itemId);
                Add(ins, "@date", layer.LayerDate);
                Add(ins, "@qin", Math.Max(layer.QtyIn, 0m));
                Add(ins, "@rem", layer.QtyRemaining);
                Add(ins, "@cost", layer.UnitCost);
                await ins.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }

        var delta = state.Value - balanceBefore;
        var oldAvg = qtyBefore > 0 ? ValuationMath.RoundRate(balanceBefore / qtyBefore) : 0m;
        KeyDetail? detail = null;
        if (delta != 0m || oldAvg != displayRate)
            detail = new KeyDetail(warehouseId, itemId, itemCode, itemName,
                accInventory, accCogs, state.Quantity, oldAvg, displayRate, balanceBefore, state.Value);
        return (replayed, delta, detail);
    }

    private static decimal ReplayReceiptRate(
        MovementRow movement, long movementItemId, string method, decimal standardCost, ValuationState state,
        IReadOnlyDictionary<(string DocNo, long ItemId), decimal> transferOutRates,
        IReadOnlyDictionary<string, string> originalDocByReturnDoc,
        IReadOnlyDictionary<string, decimal> issueRateByDoc)
    {
        if (method == ValuationMath.Standard) return standardCost;
        switch (movement.Type)
        {
            case "SRT":
                // Linked return: re-enter at the original issue's
                // replayed rate. Unlinked: the recorded entry rate for
                // engine rows; legacy rows recorded the selling price,
                // so fall back to the current replayed rate instead.
                if (originalDocByReturnDoc.TryGetValue(movement.DocNo, out var original)
                    && issueRateByDoc.TryGetValue(original, out var originalRate))
                    return originalRate;
                return state.DisplayRate > 0 ? state.DisplayRate : movement.UnitCost;
            case "TRANSFER_IN":
                // In at the matching transfer-out's rate (same document
                // number + item), else the recorded entry cost.
                return transferOutRates.TryGetValue((movement.DocNo, movementItemId), out var outRate)
                    ? outRate
                    : movement.UnitCost;
            case "CNT":
            case "COUNT_CLOSE":
                // Surplus enters at the current rate (design); the
                // recorded count cost is only the no-rate fallback.
                return state.DisplayRate > 0 ? state.DisplayRate : movement.UnitCost;
            default:
                // Purchases, stock-in, opening, manufacturing produce:
                // the recorded unit_cost IS the actual entry cost.
                return movement.UnitCost;
        }
    }

    private static decimal Fallback(decimal cardAvg, decimal lastPurchase, decimal standardCost, ValuationState state)
    {
        if (state.DisplayRate > 0) return state.DisplayRate;
        if (cardAvg > 0) return cardAvg;
        if (lastPurchase > 0) return lastPurchase;
        return standardCost;
    }

    /// <summary>Document numbers of generated stock-document reversal
    /// documents (ENT/EXT compensating an ENT/EXT/OPN original, via
    /// document_reversals): their movements carry the original
    /// movement's exact cost and replay must preserve it.</summary>
    private async Task<HashSet<string>> LoadStockReversalDocsAsync(
        DbConnection connection, DbTransaction transaction, string company, CancellationToken ct)
    {
        var docs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!PartyLedger.TableExists(connection, transaction, _provider, "document_reversals"))
            return docs;
        await using var cmd = CreateCommand(connection, transaction, $"""
            SELECT d.doc_no
            FROM document_reversals r
            JOIN purchase_documents d
              ON d.doc_id = r.reversal_doc_id
             AND d.doc_kind IN ('ENT', 'EXT')
             AND {NotDeleted.Replace("is_deleted", "d.is_deleted")}
            WHERE r.status = 'Completed'
              AND r.original_doc_kind IN ('StockIn', 'StockOut', 'OpeningStock', 'ENT', 'EXT', 'OPN')
              AND (r.company_id = @c OR d.company_id = @c)
            """);
        Add(cmd, "@c", company);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var doc = ValuationText.ToText(reader.GetValue(0));
            if (!string.IsNullOrWhiteSpace(doc)) docs.Add(doc);
        }
        return docs;
    }

    private async Task<Dictionary<(string DocNo, long ItemId), decimal>> LoadTransferOutRatesAsync(
        DbConnection connection, DbTransaction transaction, string company, CancellationToken ct)
    {
        // Keyed by (document_no, item_id); stored in a flat map the
        // caller probes with the movement's own item.
        var map = new Dictionary<(string, long), decimal>();
        await using var cmd = CreateCommand(connection, transaction, $"""
            SELECT document_no, item_id, COALESCE(valuation_rate, unit_cost)
            FROM item_stock_movements
            WHERE company_id = @c AND movement_type = 'TRANSFER_OUT' AND {NotDeleted}
            """);
        Add(cmd, "@c", company);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var doc = ValuationText.ToText(reader.GetValue(0)) ?? string.Empty;
            var item = Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture);
            map[(doc, item)] = ValuationText.ToDecimal(reader.GetValue(2));
        }
        return map;
    }

    private async Task<Dictionary<string, string>> LoadOriginalDocsAsync(
        DbConnection connection, DbTransaction transaction, string company, CancellationToken ct)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in new[] { "sales_documents", "purchase_documents" })
        {
            await using var cmd = CreateCommand(connection, transaction, $"""
                SELECT doc_no, original_doc_no FROM {table}
                WHERE company_id = @c AND {NotDeleted}
                  AND original_doc_no IS NOT NULL AND original_doc_no <> ''
                """);
            Add(cmd, "@c", company);
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var doc = ValuationText.ToText(reader.GetValue(0));
                var original = ValuationText.ToText(reader.GetValue(1));
                if (!string.IsNullOrWhiteSpace(doc) && !string.IsNullOrWhiteSpace(original))
                    map[doc] = original;
            }
        }
        return map;
    }

    private async Task EnsurePeriodOpenAsync(
        DbConnection connection, DbTransaction transaction, string company,
        long? warehouseFilter, long? itemFilter, DateOnly fromDate, string fromText, CancellationToken ct)
    {
        // Fiscal periods key the company by Guid; stock keys it by code.
        // A company with no fiscal years has no configured period control.
        var companyGuid = await ResolveCompanyGuidAsync(
            connection, transaction, company, ct).ConfigureAwait(false);
        if (companyGuid == Guid.Empty) return;

        await using var check = CreateCommand(connection, transaction, $"""
            SELECT COUNT(*)
            FROM item_stock_movements m
            WHERE m.company_id = @stockCompany AND m.{(IsPg ? "is_deleted = FALSE" : "is_deleted = 0")}
              AND m.movement_date >= @from
              AND (@w IS NULL OR m.warehouse_id = @w)
              AND (@item IS NULL OR m.item_id = @item)
              AND EXISTS (
                  SELECT 1 FROM fiscal_years configured
                  WHERE configured.company_id = @company
              )
              AND NOT EXISTS (
                  SELECT 1
                  FROM fiscal_periods fp
                  JOIN fiscal_years fy ON fy.fiscal_year_id = fp.fiscal_year_id
                  WHERE fp.company_id = @company
                    AND fp.status = 'OPEN'
                    AND fy.is_closed = {(IsPg ? "FALSE" : "0")}
                    AND m.movement_date >= fp.start_date
                    AND m.movement_date <= fp.end_date
              )
            """);
        Add(check, "@stockCompany", company);
        Add(check, "@company", IsPg ? (object)companyGuid : companyGuid.ToString("D"));
        Add(check, "@from", IsPg
            ? (object)DateTime.SpecifyKind(fromDate.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc)
            : fromText);
        Add(check, "@w", (object?)warehouseFilter ?? DBNull.Value);
        Add(check, "@item", (object?)itemFilter ?? DBNull.Value);
        var blocked = Convert.ToInt64(
            await check.ExecuteScalarAsync(ct).ConfigureAwait(false),
            CultureInfo.InvariantCulture);
        if (blocked > 0)
            throw new AppError(ErrorCodes.RecalculationClosedPeriod,
                $"Recalculate Costs cannot rewrite stock movements outside open fiscal periods (from date '{fromText}').",
                fromText);
    }

    private async Task RefreshItemCardAsync(
        DbConnection connection, DbTransaction transaction, string company, long itemId, CancellationToken ct)
    {
        decimal qty = 0m, value = 0m;
        await using (var cmd = CreateCommand(connection, transaction, $"""
            SELECT COALESCE(SUM(available_qty), 0), COALESCE(SUM(stock_value), 0)
            FROM item_stock_balances
            WHERE company_id = @c AND item_id = @m AND {NotDeleted}
            """))
        {
            Add(cmd, "@c", company);
            Add(cmd, "@m", itemId);
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                qty = ValuationText.ToDecimal(reader.GetValue(0));
                value = ValuationText.ToDecimal(reader.GetValue(1));
            }
        }
        if (qty <= 0) return;
        await using var upd = CreateCommand(connection, transaction,
            "UPDATE items SET avg_cost = @avg WHERE company_id = @c AND item_id = @m");
        Add(upd, "@avg", ValuationMath.RoundRate(value / qty));
        Add(upd, "@c", company);
        Add(upd, "@m", itemId);
        await upd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static string NormalizeDateText(object? value)
    {
        return value switch
        {
            null or DBNull => string.Empty,
            DateTime dt => dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            _ => Truncate(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty)
        };

        static string Truncate(string s) => s.Length >= 10 ? s[..10] : s;
    }

    private DbConnection CreateConnection() => IsPg
        ? new GuardedPgConnection(_connectionString)
        : new SqliteConnection(_connectionString);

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

    private static string NormalizeProvider(string provider) => provider.Trim().ToLowerInvariant() switch
    {
        "sqlite" or "sqlite3" => "SQLite",
        "postgres" or "postgresql" or "npgsql" => "PostgreSQL",
        _ => throw new NotSupportedException($"Unsupported database provider '{provider}'. Use SQLite or PostgreSQL.")
    };
}

/// <summary>Outcome of a Recalculate Costs run.</summary>
public sealed record RecalculationResult(string JobId, int MovementsReplayed, decimal ValueDelta);
