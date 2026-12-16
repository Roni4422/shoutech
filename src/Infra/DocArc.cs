using System.Data.Common;
using System.Globalization;
using ShouTech.Domain;

namespace ShouTech.Infrastructure;

/// <summary>
/// Document archiving, retention policy and legal hold (migration
/// 170). Compared Microsoft Purview / Dynamics 365 retention labels
/// and legal hold (a hold suspends disposition regardless of the
/// retention schedule; release is a separate audited act) and the
/// ERPNext/Odoo archive flag (archived records leave active work but
/// stay in the database), adapted as ShouTech's own: one registry
/// (<c>doc_archive_state</c>) covers the three posting subjects -
/// sales_documents, purchase_documents (invoices, returns, stock and
/// chain documents) and journal_entries (journals and the
/// cash/payment/receipt vouchers, which are journal entries here).
/// There is no document registry table in the schema, so the
/// registry keys subjects by (company, table, key) and snapshots
/// kind/number/date for reporting after purge. Every method runs
/// inside the caller's transaction, so an archive/hold change, its
/// audit event (<c>doc_archive_events</c>, append-only and kept
/// after purge) and any guarded purge/bin action commit or roll
/// back together. Permission checks stay with the app-layer caller
/// (the BinRepo pattern); this layer enforces state, company scope
/// and the retention/hold rules themselves.
/// </summary>
public static class DocArchive
{
    public const string SalesTable = "sales_documents";
    public const string PurchaseTable = "purchase_documents";
    public const string JournalTable = "journal_entries";
    // Migration 186: legal hold (and archive state) extends beyond the
    // three posting subjects to the record tables of cheques,
    // manufacturing, HR, fixed assets and CRM. Their canonical
    // delete/bin/mutation paths consult the same registry through
    // GuardMutation/GuardBin/GuardPurge; the retention sweep stays
    // scoped to the original posting subjects.
    public const string ChequesTable = "cheques";
    public const string MfgOrdersTable = "mfg_orders";
    public const string MfgJobCardsTable = "mfg_job_cards";
    public const string HrEmployeesTable = "hr_employees";
    public const string HrPayrollRunsTable = "hr_payroll_runs";
    public const string HrSettlementsTable = "hr_final_settlements";
    public const string FixedAssetsTable = "fixed_assets";
    public const string CrmLeadsTable = "crm_leads";
    public const string CrmOpportunitiesTable = "crm_opportunities";
    public const string CrmActivitiesTable = "crm_activities";
    public const string CrmCampaignsTable = "crm_campaigns";
    public const string CrmServiceRequestsTable = "crm_service_requests";

    /// <summary>Every table the archive/hold registry can key.</summary>
    public static readonly IReadOnlyList<string> SubjectTables = new[]
    {
        SalesTable, PurchaseTable, JournalTable, ChequesTable,
        MfgOrdersTable, MfgJobCardsTable, HrEmployeesTable,
        HrPayrollRunsTable, HrSettlementsTable, FixedAssetsTable,
        CrmLeadsTable, CrmOpportunitiesTable, CrmActivitiesTable,
        CrmCampaignsTable, CrmServiceRequestsTable
    };

    public static bool IsSubject(string? subjectTable)
        => subjectTable is not null && Descriptors.ContainsKey(subjectTable);

    /// <summary>How one subject table maps onto the registry snapshot:
    /// key/kind/number/date/status expressions (fixed identifiers from
    /// this table only, never caller input) and the statuses that
    /// count as posted/final for archiving. A null PostedStatuses
    /// means any live record may be archived.</summary>
    private sealed record Descriptor(
        string KeyColumn, string KindExpr, string NoExpr, string DateExpr,
        string StatusExpr, string[]? PostedStatuses);

    private static readonly IReadOnlyDictionary<string, Descriptor> Descriptors =
        new Dictionary<string, Descriptor>(StringComparer.Ordinal)
        {
            [SalesTable] = new("doc_id", "doc_kind", "doc_no", "doc_date", "status", new[] { "Posted" }),
            [PurchaseTable] = new("doc_id", "doc_kind", "doc_no", "doc_date", "status", new[] { "Posted" }),
            [JournalTable] = new("journal_entry_id", "COALESCE(source_doc_type, 'JRN')",
                "COALESCE(document_number, '')", "entry_date", "status", new[] { "1" }),
            [ChequesTable] = new("id", "'CHQ' || direction", "cheque_no",
                "COALESCE(issue_date, due_date)", "status",
                new[] { "InPortfolio", "Issued", "Deposited", "Cleared", "Bounced", "Endorsed" }),
            [MfgOrdersTable] = new("id", "'MFG'", "CAST(doc_no AS TEXT)", "doc_date", "status",
                new[] { "Posted" }),
            [MfgJobCardsTable] = new("id", "'JOB'", "CAST(step_no AS TEXT)",
                "COALESCE(CAST(started_at AS TEXT), CAST(created_at AS TEXT))", "status",
                new[] { "Completed", "InProgress" }),
            [HrEmployeesTable] = new("id", "'EMP'", "employee_code",
                "COALESCE(CAST(hire_date AS TEXT), CAST(created_at AS TEXT))", "status", null),
            [HrPayrollRunsTable] = new("id", "'PAY'", "run_no", "period_to", "status",
                new[] { "Posted" }),
            [HrSettlementsTable] = new("id", "'EOS'", "settlement_no", "termination_date",
                "status", new[] { "Posted", "Final" }),
            [FixedAssetsTable] = new("asset_id", "'AST'", "asset_code", "purchase_date",
                "status", null),
            [CrmLeadsTable] = new("lead_id", "'LEAD'", "lead_name",
                "CAST(created_at AS TEXT)", "status", null),
            [CrmOpportunitiesTable] = new("opp_id", "'OPP'", "title",
                "COALESCE(CAST(expected_close_date AS TEXT), CAST(created_at AS TEXT))",
                "'Open'", null),
            [CrmActivitiesTable] = new("activity_id", "'ACT'", "subject",
                "COALESCE(CAST(due_at AS TEXT), CAST(created_at AS TEXT))", "status", null),
            [CrmCampaignsTable] = new("campaign_id", "'CMP'", "name",
                "COALESCE(CAST(start_date AS TEXT), CAST(created_at AS TEXT))", "status", null),
            [CrmServiceRequestsTable] = new("request_id", "'SVC'", "request_no",
                "COALESCE(CAST(opened_date AS TEXT), CAST(created_at AS TEXT))", "status", null),
        };

    public const string ActionArchive = "ARCHIVE";
    public const string ActionUnarchive = "UNARCHIVE";
    public const string ActionHold = "HOLD";
    public const string ActionRelease = "RELEASE";

    /// <summary>Company retention policy (company_options, migration
    /// 170). Zero disables that leg: no retention floor on purge and
    /// manual archiving only. The dead AppConfig RetentionDays values
    /// are not this policy; this one is per company and consumed by
    /// the purge guard and the archive sweep below.</summary>
    public sealed record Policy(int RetentionDays, int ArchiveAfterDays)
    {
        public static Policy Off { get; } = new(0, 0);
    }

    public sealed record State(
        string CompanyId, string SubjectTable, string SubjectKey,
        string DocKind, string DocNo, string? DocDate,
        bool IsArchived, string? ArchivedAt, string? ArchivedBy,
        bool LegalHold, string? HoldReason, string? HoldBy, string? HoldAt);

    /// <summary>One subject the retention policy currently allows to
    /// archive (posted, live, old enough) or to purge (binned, not
    /// held, retention reached).</summary>
    public sealed record Eligible(
        string SubjectTable, string SubjectKey, string DocKind,
        string DocNo, string? DocDate, string Status);

    public sealed record Event(
        string CompanyId, string SubjectTable, string SubjectKey,
        string DocKind, string DocNo, string Action, string Actor,
        string? Reason, string CreatedAt);

    // ------------------------------------------------------------- state

    public static async Task<State?> GetStateAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, string subjectTable, string subjectKey,
        CancellationToken cancellationToken = default)
    {
        ValidateSubject(subjectTable, subjectKey);
        await using var command = CreateCommand(connection, transaction, """
            SELECT company_id, subject_table, subject_key, doc_kind, doc_no, doc_date,
                   is_archived, archived_at, archived_by,
                   legal_hold, hold_reason, hold_by, hold_at
            FROM doc_archive_state
            WHERE company_id = @c AND subject_table = @t AND subject_key = @k
            """);
        Add(command, "@c", companyId); Add(command, "@t", subjectTable); Add(command, "@k", subjectKey);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadState(reader) : null;
    }

    public static async Task<IReadOnlyList<State>> ListStatesAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, bool archivedOnly = false, bool heldOnly = false,
        CancellationToken cancellationToken = default)
    {
        var isPg = IsPg(provider);
        var filter = (archivedOnly ? $" AND is_archived = {(isPg ? "TRUE" : "1")}" : string.Empty)
            + (heldOnly ? $" AND legal_hold = {(isPg ? "TRUE" : "1")}" : string.Empty);
        await using var command = CreateCommand(connection, transaction, $"""
            SELECT company_id, subject_table, subject_key, doc_kind, doc_no, doc_date,
                   is_archived, archived_at, archived_by,
                   legal_hold, hold_reason, hold_by, hold_at
            FROM doc_archive_state
            WHERE company_id = @c{filter}
            ORDER BY subject_table, doc_date, doc_no
            """);
        Add(command, "@c", companyId);
        var rows = new List<State>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            rows.Add(ReadState(reader));
        return rows;
    }

    public static async Task<IReadOnlyList<Event>> ListEventsAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, string subjectTable, string subjectKey,
        CancellationToken cancellationToken = default)
    {
        ValidateSubject(subjectTable, subjectKey);
        // Insertion order is the audit truth: SQLite CURRENT_TIMESTAMP
        // has one-second resolution and event ids are random Guids,
        // so (created_at, event_id) scrambles an archive/unarchive
        // pair written inside the same second. SQLite orders by
        // rowid (the table is append-only); PostgreSQL timestamptz
        // has microsecond resolution, safe with the id tiebreak.
        // Same pattern as CrmRp stage history.
        var orderBy = IsPg(provider) ? "created_at, event_id" : "rowid";
        await using var command = CreateCommand(connection, transaction, $"""
            SELECT company_id, subject_table, subject_key, doc_kind, doc_no,
                   action, actor, reason, created_at
            FROM doc_archive_events
            WHERE company_id = @c AND subject_table = @t AND subject_key = @k
            ORDER BY {orderBy}
            """);
        Add(command, "@c", companyId); Add(command, "@t", subjectTable); Add(command, "@k", subjectKey);
        var rows = new List<Event>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            rows.Add(new Event(
                Text(reader, 0), Text(reader, 1), Text(reader, 2), Text(reader, 3),
                Text(reader, 4), Text(reader, 5), Text(reader, 6),
                reader.IsDBNull(7) ? null : Text(reader, 7), Text(reader, 8)));
        return rows;
    }

    // ---------------------------------------------------- archive / hold

    /// <summary>Archives a posted, live document/journal. Draft,
    /// cancelled/reversed and binned subjects are refused: archiving
    /// is the end of a completed record's active life, not a second
    /// recycle bin. Re-archiving is a state conflict, never a
    /// silent no-op, so the audit trail stays exact.</summary>
    public static async Task<State> ArchiveAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, IReadOnlyList<string> companyKeys,
        string subjectTable, string subjectKey, string actor,
        string? reason = null, CancellationToken cancellationToken = default)
    {
        var subject = await LoadSubjectAsync(connection, transaction, provider,
            companyKeys, subjectTable, subjectKey, cancellationToken).ConfigureAwait(false);
        if (subject.IsDeleted || !subject.IsPosted)
            throw Conflict("Only a posted, live document can be archived.");
        var state = await GetStateAsync(connection, transaction, provider,
            companyId, subjectTable, subjectKey, cancellationToken).ConfigureAwait(false);
        if (state is { IsArchived: true })
            throw Conflict("The document is already archived.");
        await UpsertStateAsync(connection, transaction, provider, companyId,
            subject, actor, archived: true, hold: null, cancellationToken).ConfigureAwait(false);
        await WriteEventAsync(connection, transaction, companyId, subject,
            ActionArchive, actor, reason, cancellationToken).ConfigureAwait(false);
        return (await GetStateAsync(connection, transaction, provider,
            companyId, subjectTable, subjectKey, cancellationToken).ConfigureAwait(false))!;
    }

    public static async Task<State> UnarchiveAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, IReadOnlyList<string> companyKeys,
        string subjectTable, string subjectKey, string actor,
        string? reason = null, CancellationToken cancellationToken = default)
    {
        var subject = await LoadSubjectAsync(connection, transaction, provider,
            companyKeys, subjectTable, subjectKey, cancellationToken).ConfigureAwait(false);
        var state = await GetStateAsync(connection, transaction, provider,
            companyId, subjectTable, subjectKey, cancellationToken).ConfigureAwait(false);
        if (state is not { IsArchived: true })
            throw Conflict("The document is not archived.");
        await UpsertStateAsync(connection, transaction, provider, companyId,
            subject, actor, archived: false, hold: null, cancellationToken).ConfigureAwait(false);
        await WriteEventAsync(connection, transaction, companyId, subject,
            ActionUnarchive, actor, reason, cancellationToken).ConfigureAwait(false);
        return (await GetStateAsync(connection, transaction, provider,
            companyId, subjectTable, subjectKey, cancellationToken).ConfigureAwait(false))!;
    }

    /// <summary>Places a legal hold. Any existing subject may be
    /// held, including a draft or an already binned record - that is
    /// the point: disposition stops wherever the record currently
    /// sits. A reason is mandatory; a hold without one is not
    /// defensible later.</summary>
    public static async Task<State> PlaceHoldAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, IReadOnlyList<string> companyKeys,
        string subjectTable, string subjectKey, string actor, string reason,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new AppError(ErrorCodes.LegalHoldReasonRequired,
                "A legal hold requires a reason.");
        var subject = await LoadSubjectAsync(connection, transaction, provider,
            companyKeys, subjectTable, subjectKey, cancellationToken).ConfigureAwait(false);
        var state = await GetStateAsync(connection, transaction, provider,
            companyId, subjectTable, subjectKey, cancellationToken).ConfigureAwait(false);
        if (state is { LegalHold: true })
            throw Conflict("The document is already under legal hold.");
        await UpsertStateAsync(connection, transaction, provider, companyId,
            subject, actor, archived: null, hold: (true, reason.Trim()),
            cancellationToken).ConfigureAwait(false);
        await WriteEventAsync(connection, transaction, companyId, subject,
            ActionHold, actor, reason.Trim(), cancellationToken).ConfigureAwait(false);
        return (await GetStateAsync(connection, transaction, provider,
            companyId, subjectTable, subjectKey, cancellationToken).ConfigureAwait(false))!;
    }

    public static async Task<State> ReleaseHoldAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, IReadOnlyList<string> companyKeys,
        string subjectTable, string subjectKey, string actor,
        string? reason = null, CancellationToken cancellationToken = default)
    {
        var subject = await LoadSubjectAsync(connection, transaction, provider,
            companyKeys, subjectTable, subjectKey, cancellationToken).ConfigureAwait(false);
        var state = await GetStateAsync(connection, transaction, provider,
            companyId, subjectTable, subjectKey, cancellationToken).ConfigureAwait(false);
        if (state is not { LegalHold: true })
            throw Conflict("The document is not under legal hold.");
        await UpsertStateAsync(connection, transaction, provider, companyId,
            subject, actor, archived: null, hold: (false, null),
            cancellationToken).ConfigureAwait(false);
        await WriteEventAsync(connection, transaction, companyId, subject,
            ActionRelease, actor, reason, cancellationToken).ConfigureAwait(false);
        return (await GetStateAsync(connection, transaction, provider,
            companyId, subjectTable, subjectKey, cancellationToken).ConfigureAwait(false))!;
    }

    // ------------------------------------------------------------ guards

    /// <summary>The disposition gate every permanent-delete path must
    /// pass inside its own transaction: an active legal hold blocks
    /// purge outright, and the retention floor blocks it until the
    /// record is old enough. A missing registry table (database not
    /// yet migrated to 170) means no holds can exist, so the guard
    /// passes - the migrator runs before any window opens.</summary>
    public static async Task GuardPurgeAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, IReadOnlyList<string> companyKeys,
        string subjectTable, string subjectKey,
        Policy policy, DateOnly today,
        CancellationToken cancellationToken = default)
    {
        ValidateSubject(subjectTable, subjectKey);
        if (!PartyLedger.TableExists(connection, transaction, provider, "doc_archive_state"))
            return;
        var state = await GetStateAsync(connection, transaction, provider,
            companyId, subjectTable, subjectKey, cancellationToken).ConfigureAwait(false);
        if (state is { LegalHold: true })
            throw new AppError(ErrorCodes.LegalHoldBlocksPurge,
                "The document is under legal hold and cannot be permanently deleted.",
                state.DocNo);
        if (policy.RetentionDays > 0)
        {
            var docDate = state?.DocDate;
            if (docDate is null)
            {
                // No registry row: read the subject's own date so the
                // floor applies to never-archived records too.
                var subject = await TryLoadSubjectAsync(connection, transaction, provider,
                    companyKeys, subjectTable, subjectKey,
                    cancellationToken).ConfigureAwait(false);
                docDate = subject?.DocDate;
            }
            if (!TryParseDate(docDate, out var date)
                || date.AddDays(policy.RetentionDays) > today)
                throw new AppError(ErrorCodes.RetentionNotReached,
                    "The retention period for this document has not been reached; it cannot be permanently deleted yet.",
                    state?.DocNo ?? subjectKey);
        }
    }

    /// <summary>Binning (soft delete) neutralizes a posted record's
    /// effects, so a held record must not be binned either, and an
    /// archived record must be unarchived first - the archive is not
    /// a staging area for deletion.</summary>
    public static async Task GuardBinAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, string subjectTable, string subjectKey,
        CancellationToken cancellationToken = default)
    {
        ValidateSubject(subjectTable, subjectKey);
        if (!PartyLedger.TableExists(connection, transaction, provider, "doc_archive_state"))
            return;
        var state = await GetStateAsync(connection, transaction, provider,
            companyId, subjectTable, subjectKey, cancellationToken).ConfigureAwait(false);
        if (state is { LegalHold: true })
            throw new AppError(ErrorCodes.LegalHoldBlocksPurge,
                "The document is under legal hold and cannot be permanently deleted.",
                state.DocNo);
        if (state is { IsArchived: true })
            throw Conflict("The document is archived; unarchive it before moving it to the recycle bin.");
    }

    /// <summary>P1: a legal hold freezes the record itself, not only
    /// its disposition. Every canonical mutation path (draft edit,
    /// status cancel, document/journal reversal) passes this gate
    /// inside its own transaction; a held subject is refused with
    /// ARC-8607 until the hold is released. The caller may key the
    /// company by code or by Guid text — the registry row (keyed by
    /// code) is matched through the companies table either way, so a
    /// Guid-keyed repository cannot slip past a code-keyed hold.
    /// A missing registry table means no holds can exist.</summary>
    public static void GuardMutation(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyKey, string subjectTable, string subjectKey)
    {
        ValidateSubject(subjectTable, subjectKey);
        if (!PartyLedger.TableExists(connection, transaction, provider, "doc_archive_state"))
            return;
        var held = IsPg(provider) ? "TRUE" : "1";
        using var command = CreateCommand(connection, transaction, $"""
            SELECT doc_no FROM doc_archive_state
            WHERE subject_table = @t AND subject_key = @k AND legal_hold = {held}
              AND (company_id = @c
                   OR company_id IN (SELECT company_code FROM companies
                                     WHERE CAST(company_id AS TEXT) = @c)
                   OR company_id IN (SELECT CAST(company_id AS TEXT) FROM companies
                                     WHERE company_code = @c))
            """);
        Add(command, "@t", subjectTable);
        Add(command, "@k", subjectKey);
        Add(command, "@c", companyKey.Trim());
        var docNo = command.ExecuteScalar();
        if (docNo is not null and not DBNull)
            throw new AppError(ErrorCodes.LegalHoldBlocksMutation,
                $"The document '{docNo}' is under legal hold and cannot be changed, cancelled or reversed.",
                Convert.ToString(docNo, CultureInfo.InvariantCulture) ?? subjectKey);
    }

    /// <summary>Async form of <see cref="GuardMutation"/> for the
    /// repository paths that already run async.</summary>
    public static Task GuardMutationAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyKey, string subjectTable, string subjectKey,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        GuardMutation(connection, transaction, provider, companyKey, subjectTable, subjectKey);
        return Task.CompletedTask;
    }

    /// <summary>Removes the state row inside the purge transaction.
    /// The events table keeps the full archive/hold history.</summary>
    public static async Task RemoveStateAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, string subjectTable, string subjectKey,
        CancellationToken cancellationToken = default)
    {
        ValidateSubject(subjectTable, subjectKey);
        if (!PartyLedger.TableExists(connection, transaction, provider, "doc_archive_state"))
            return;
        await ExecAsync(connection, transaction,
            "DELETE FROM doc_archive_state WHERE company_id = @c AND subject_table = @t AND subject_key = @k",
            cancellationToken,
            ("@c", companyId), ("@t", subjectTable), ("@k", subjectKey)).ConfigureAwait(false);
    }

    // ----------------------------------------------------------- policy

    /// <summary>Reads the company retention policy. A missing table
    /// or row (pre-170 database, company never opened Options) is
    /// the off policy, matching CompanyOptions.Defaults.</summary>
    public static async Task<Policy> LoadPolicyAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, CancellationToken cancellationToken = default)
    {
        if (!PartyLedger.TableExists(connection, transaction, provider, "company_options"))
            return Policy.Off;
        try
        {
            await using var command = CreateCommand(connection, transaction,
                "SELECT doc_retention_days, doc_archive_after_days FROM company_options WHERE company_id = @c");
            Add(command, "@c", companyId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                return Policy.Off;
            return new Policy(
                Math.Max(0, Int(reader, 0)), Math.Max(0, Int(reader, 1)));
        }
        catch (DbException)
        {
            // Pre-170 company_options without the retention columns.
            return Policy.Off;
        }
    }

    /// <summary>Posted, live subjects old enough for the archive
    /// sweep and not already archived. Empty when the archive leg
    /// of the policy is off.</summary>
    public static async Task<IReadOnlyList<Eligible>> ListArchiveEligibleAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, IReadOnlyList<string> companyKeys, Policy policy,
        DateOnly today, int limit = 500,
        CancellationToken cancellationToken = default)
    {
        if (policy.ArchiveAfterDays <= 0)
            return Array.Empty<Eligible>();
        var cutoff = today.AddDays(-policy.ArchiveAfterDays)
            .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return await ListEligibleAsync(connection, transaction, provider,
            companyId, companyKeys, cutoff, archive: true, policy, today,
            limit, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Binned subjects the policy allows to purge now: not
    /// held and retention reached. Posted journals are excluded -
    /// they can be restored but never purged (existing bin rule).</summary>
    public static async Task<IReadOnlyList<Eligible>> ListPurgeEligibleAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, IReadOnlyList<string> companyKeys, Policy policy,
        DateOnly today, int limit = 500,
        CancellationToken cancellationToken = default)
    {
        var cutoff = policy.RetentionDays > 0
            ? today.AddDays(-policy.RetentionDays)
                .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : "9999-12-31";
        return await ListEligibleAsync(connection, transaction, provider,
            companyId, companyKeys, cutoff, archive: false, policy, today,
            limit, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The retention consumer: archives every currently
    /// eligible subject (bounded batch), each with its audit event,
    /// inside the caller's transaction. Returns how many were
    /// archived; zero when the policy leg is off.</summary>
    public static async Task<int> ArchiveEligibleAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, IReadOnlyList<string> companyKeys, Policy policy,
        DateOnly today, string actor, int limit = 500,
        CancellationToken cancellationToken = default)
    {
        var eligible = await ListArchiveEligibleAsync(connection, transaction,
            provider, companyId, companyKeys, policy, today, limit,
            cancellationToken).ConfigureAwait(false);
        foreach (var item in eligible)
            await ArchiveAsync(connection, transaction, provider, companyId,
                companyKeys, item.SubjectTable, item.SubjectKey, actor,
                "Retention archive sweep", cancellationToken).ConfigureAwait(false);
        return eligible.Count;
    }

    private static async Task<IReadOnlyList<Eligible>> ListEligibleAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, IReadOnlyList<string> companyKeys, string cutoff,
        bool archive, Policy policy, DateOnly today, int limit,
        CancellationToken cancellationToken)
    {
        var isPg = IsPg(provider);
        var keys = companyKeys.Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (keys.Length == 0) keys = new[] { companyId };
        var inList = string.Join(", ", keys.Select((_, i) => $"@k{i}"));
        var deleted = isPg ? "TRUE" : "1";
        var live = isPg ? "FALSE" : "0";
        // Date comparison on the ISO text prefix works for both
        // providers (doc_date/entry_date are ISO dates; PostgreSQL
        // date casts to the same text form).
        var docFilter = archive
            ? $"d.status = 'Posted' AND d.is_deleted = {live} AND substr(CAST(d.doc_date AS TEXT), 1, 10) <= @cutoff"
            : $"d.is_deleted = {deleted} AND substr(CAST(d.doc_date AS TEXT), 1, 10) <= @cutoff";
        var jrnFilter = archive
            ? $"d.status = 1 AND d.is_deleted = {live} AND substr(CAST(d.entry_date AS TEXT), 1, 10) <= @cutoff"
            : $"d.status <> 1 AND d.is_deleted = {deleted} AND substr(CAST(d.entry_date AS TEXT), 1, 10) <= @cutoff";
        var stateJoin = archive
            ? $"LEFT JOIN doc_archive_state s ON s.company_id = @c AND s.subject_table = @t AND s.subject_key = CAST(d.doc_id AS TEXT) WHERE (s.archive_id IS NULL OR s.is_archived = {live})"
            : $"LEFT JOIN doc_archive_state s ON s.company_id = @c AND s.subject_table = @t AND s.subject_key = CAST(d.doc_id AS TEXT) WHERE (s.archive_id IS NULL OR s.legal_hold = {live})";
        var jrnJoin = archive
            ? $"LEFT JOIN doc_archive_state s ON s.company_id = @c AND s.subject_table = '{JournalTable}' AND s.subject_key = CAST(d.journal_entry_id AS TEXT) WHERE (s.archive_id IS NULL OR s.is_archived = {live})"
            : $"LEFT JOIN doc_archive_state s ON s.company_id = @c AND s.subject_table = '{JournalTable}' AND s.subject_key = CAST(d.journal_entry_id AS TEXT) WHERE (s.archive_id IS NULL OR s.legal_hold = {live})";

        var rows = new List<Eligible>();
        foreach (var table in new[] { SalesTable, PurchaseTable })
        {
            await using var command = CreateCommand(connection, transaction, $"""
                SELECT CAST(d.doc_id AS TEXT), d.doc_kind, d.doc_no,
                       CAST(d.doc_date AS TEXT), d.status
                FROM {table} d {stateJoin.Replace("@t", $"'{table}'", StringComparison.Ordinal)}
                  AND CAST(d.company_id AS TEXT) IN ({inList}) AND {docFilter}
                ORDER BY d.doc_date, d.doc_id LIMIT @limit
                """);
            BindEligible(command, companyId, keys, cutoff, limit);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                rows.Add(new Eligible(table, Text(reader, 0), Text(reader, 1),
                    Text(reader, 2), reader.IsDBNull(3) ? null : Text(reader, 3),
                    Text(reader, 4)));
        }
        await using (var command = CreateCommand(connection, transaction, $"""
            SELECT CAST(d.journal_entry_id AS TEXT), COALESCE(d.source_doc_type, 'JRN'),
                   COALESCE(d.document_number, ''), CAST(d.entry_date AS TEXT),
                   CAST(d.status AS TEXT)
            FROM journal_entries d {jrnJoin}
              AND CAST(d.company_id AS TEXT) IN ({inList}) AND {jrnFilter}
            ORDER BY d.entry_date, d.journal_entry_id LIMIT @limit
            """))
        {
            BindEligible(command, companyId, keys, cutoff, limit);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                rows.Add(new Eligible(JournalTable, Text(reader, 0), Text(reader, 1),
                    Text(reader, 2), reader.IsDBNull(3) ? null : Text(reader, 3),
                    Text(reader, 4) == "1" ? "Posted" : "Draft"));
        }
        return rows.Take(Math.Max(1, limit)).ToArray();
    }

    private static void BindEligible(DbCommand command, string companyId,
        string[] keys, string cutoff, int limit)
    {
        Add(command, "@c", companyId);
        for (var i = 0; i < keys.Length; i++) Add(command, $"@k{i}", keys[i]);
        Add(command, "@cutoff", cutoff);
        Add(command, "@limit", Math.Max(1, limit));
    }

    // ------------------------------------------------------------ subject

    private sealed record Subject(
        string Table, string Key, string DocKind, string DocNo,
        string? DocDate, bool IsPosted, bool IsDeleted);

    private static async Task<Subject> LoadSubjectAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        IReadOnlyList<string> companyKeys, string subjectTable, string subjectKey,
        CancellationToken cancellationToken)
        => await TryLoadSubjectAsync(connection, transaction, provider,
               companyKeys, subjectTable, subjectKey, cancellationToken)
               .ConfigureAwait(false)
           ?? throw new AppError(ErrorCodes.ArchiveSubjectNotFound,
               "The document was not found in this company.", subjectKey);

    private static async Task<Subject?> TryLoadSubjectAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        IReadOnlyList<string> companyKeys, string subjectTable, string subjectKey,
        CancellationToken cancellationToken)
    {
        ValidateSubject(subjectTable, subjectKey);
        var keys = companyKeys.Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (keys.Length == 0)
            throw new AppError(ErrorCodes.ArchiveSubjectNotFound,
                "The document was not found in this company.", subjectKey);
        var inList = string.Join(", ", keys.Select((_, i) => $"@k{i}"));
        var d = Descriptors[subjectTable];
        var sql = $"""
               SELECT {d.KindExpr}, {d.NoExpr},
                      CAST({d.DateExpr} AS TEXT), CAST({d.StatusExpr} AS TEXT), is_deleted
               FROM {subjectTable}
               WHERE CAST({d.KeyColumn} AS TEXT) = @key
                 AND CAST(company_id AS TEXT) IN ({inList})
               """;
        await using var command = CreateCommand(connection, transaction, sql);
        Add(command, "@key", subjectKey);
        for (var i = 0; i < keys.Length; i++) Add(command, $"@k{i}", keys[i]);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return null;
        var status = Text(reader, 3);
        return new Subject(subjectTable, subjectKey, Text(reader, 0), Text(reader, 1),
            reader.IsDBNull(2) ? null : Text(reader, 2),
            IsPosted: Descriptors[subjectTable].PostedStatuses is null
                || Descriptors[subjectTable].PostedStatuses!.Contains(status, StringComparer.OrdinalIgnoreCase),
            IsDeleted: Convert.ToBoolean(reader.GetValue(4), CultureInfo.InvariantCulture));
    }

    private static async Task UpsertStateAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, Subject subject, string actor,
        bool? archived, (bool Held, string? Reason)? hold,
        CancellationToken cancellationToken)
    {
        var isPg = IsPg(provider);
        object Bool(bool value) => isPg ? value : value ? 1 : 0;
        var sets = new List<string>
        {
            "doc_kind = excluded.doc_kind", "doc_no = excluded.doc_no",
            "doc_date = excluded.doc_date",
            "updated_at = CURRENT_TIMESTAMP", "updated_by = excluded.updated_by"
        };
        if (archived is not null)
        {
            sets.Add("is_archived = excluded.is_archived");
            sets.Add(archived.Value
                ? "archived_at = CURRENT_TIMESTAMP, archived_by = excluded.updated_by"
                : "archived_at = NULL, archived_by = NULL");
        }
        if (hold is not null)
        {
            sets.Add("legal_hold = excluded.legal_hold");
            sets.Add(hold.Value.Held
                ? "hold_reason = excluded.hold_reason, hold_by = excluded.updated_by, hold_at = CURRENT_TIMESTAMP"
                : "hold_reason = NULL, hold_by = NULL, hold_at = NULL");
        }
        await using var command = CreateCommand(connection, transaction, $"""
            INSERT INTO doc_archive_state
                (archive_id, company_id, subject_table, subject_key, doc_kind, doc_no,
                 doc_date, is_archived, archived_at, archived_by,
                 legal_hold, hold_reason, hold_by, hold_at, updated_by)
            VALUES (@id, @c, @t, @k, @kind, @no, @date,
                    @archived, {(archived == true ? "CURRENT_TIMESTAMP" : "NULL")},
                    @archivedBy, @held, @holdReason,
                    @holdBy, {(hold is { Held: true } ? "CURRENT_TIMESTAMP" : "NULL")},
                    @actor)
            ON CONFLICT(company_id, subject_table, subject_key) DO UPDATE SET
                {string.Join(", ", sets)}
            """);
        Add(command, "@id", Guid.NewGuid().ToString("D"));
        Add(command, "@c", companyId);
        Add(command, "@t", subject.Table);
        Add(command, "@k", subject.Key);
        Add(command, "@kind", subject.DocKind);
        Add(command, "@no", subject.DocNo);
        Add(command, "@date", (object?)subject.DocDate ?? DBNull.Value);
        Add(command, "@archived", Bool(archived ?? false));
        Add(command, "@archivedBy", archived == true ? Actor(actor) : DBNull.Value);
        Add(command, "@held", Bool(hold?.Held ?? false));
        Add(command, "@holdReason", (object?)hold?.Reason ?? DBNull.Value);
        Add(command, "@holdBy", hold is { Held: true } ? Actor(actor) : DBNull.Value);
        Add(command, "@actor", Actor(actor));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteEventAsync(
        DbConnection connection, DbTransaction transaction, string companyId,
        Subject subject, string action, string actor, string? reason,
        CancellationToken cancellationToken)
    {
        await ExecAsync(connection, transaction, """
            INSERT INTO doc_archive_events
                (event_id, company_id, subject_table, subject_key, doc_kind, doc_no,
                 action, actor, reason)
            VALUES (@id, @c, @t, @k, @kind, @no, @action, @actor, @reason)
            """, cancellationToken,
            ("@id", Guid.NewGuid().ToString("D")), ("@c", companyId),
            ("@t", subject.Table), ("@k", subject.Key),
            ("@kind", subject.DocKind), ("@no", subject.DocNo),
            ("@action", action), ("@actor", Actor(actor)),
            ("@reason", (object?)NullIfBlank(reason) ?? DBNull.Value)).ConfigureAwait(false);
    }

    // ------------------------------------------------------------ helpers

    private static void ValidateSubject(string subjectTable, string subjectKey)
    {
        if (!IsSubject(subjectTable)
            || string.IsNullOrWhiteSpace(subjectKey))
            throw new AppError(ErrorCodes.ArchiveSubjectNotFound,
                "The document was not found in this company.", subjectKey ?? string.Empty);
    }

    private static AppError Conflict(string message)
        => new(ErrorCodes.ArchiveStateConflict, message);

    private static string Actor(string? actor)
        => string.IsNullOrWhiteSpace(actor) ? "system" : actor.Trim();

    private static string? NullIfBlank(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool TryParseDate(string? value, out DateOnly date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(value) || value.Length < 10)
            return false;
        return DateOnly.TryParseExact(value[..10], "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    private static State ReadState(DbDataReader reader) => new(
        Text(reader, 0), Text(reader, 1), Text(reader, 2), Text(reader, 3),
        Text(reader, 4), reader.IsDBNull(5) ? null : Text(reader, 5),
        Convert.ToBoolean(reader.GetValue(6), CultureInfo.InvariantCulture),
        reader.IsDBNull(7) ? null : Text(reader, 7),
        reader.IsDBNull(8) ? null : Text(reader, 8),
        Convert.ToBoolean(reader.GetValue(9), CultureInfo.InvariantCulture),
        reader.IsDBNull(10) ? null : Text(reader, 10),
        reader.IsDBNull(11) ? null : Text(reader, 11),
        reader.IsDBNull(12) ? null : Text(reader, 12));

    private static string Text(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal)
            ? string.Empty
            : Convert.ToString(reader.GetValue(ordinal), CultureInfo.InvariantCulture) ?? string.Empty;

    private static int Int(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal)
            ? 0
            : Convert.ToInt32(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static bool IsPg(string provider)
        => string.Equals(GlPosting.NormalizeProvider(provider), "PostgreSQL",
            StringComparison.OrdinalIgnoreCase);

    private static DbCommand CreateCommand(
        DbConnection connection, DbTransaction transaction, string sql)
    {
        var command = connection.CreateCommand();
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

    private static async Task ExecAsync(
        DbConnection connection, DbTransaction transaction, string sql,
        CancellationToken cancellationToken,
        params (string Name, object Value)[] parameters)
    {
        await using var command = CreateCommand(connection, transaction, sql);
        foreach (var (name, value) in parameters) Add(command, name, value);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
